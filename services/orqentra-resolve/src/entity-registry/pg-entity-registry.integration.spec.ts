import { Pool, PoolClient } from 'pg';
import { proposalEvidenceFingerprint, subjectEvidenceDigest } from './evidence-digest';
import { EntityType } from './entity-vocabulary';
import { rankCandidates } from './matching-policy';
import { entityNameKey } from './name-key';
import { ENTITY_REGISTRY_SQL, EntityRegistryPool, PgEntityRegistry } from './pg-entity-registry';
import { EntityRegistryFailure } from './registry-errors';
import { EntitySubject } from './subject-carrier';

/**
 * S13-3 — REAL PostgreSQL 16, REAL V044, REAL RLS, the REAL orqentra_resolve role, through the PRODUCTION
 * PgEntityRegistry.
 *
 * Runs only under scripts/test-resolve-registry-core-harness.ps1, which starts a THROWAWAY cluster, applies Flyway
 * V001 → V044 (frozen bytes), runs the committed orqentra_resolve bootstrap and grant scripts UNMODIFIED, gives the role
 * a per-run password inside that container only, and hands this suite a DIRECT LOGIN as orqentra_resolve (no SET ROLE,
 * no BYPASSRLS) plus the disposable OWNER, used ONLY to seed and inspect fixtures. Without the harness the suite is
 * skipped — it never touches real development.
 */

const env = {
  host: process.env.RESOLVE_REGISTRY_DB_HOST,
  port: process.env.RESOLVE_REGISTRY_DB_PORT,
  database: process.env.RESOLVE_REGISTRY_DB_DATABASE,
  user: process.env.RESOLVE_REGISTRY_DB_USER,
  password: process.env.RESOLVE_REGISTRY_DB_PASSWORD,
  ownerPassword: process.env.RESOLVE_REGISTRY_DB_OWNER_PASSWORD,
};
const configured = Object.values(env).every((v) => typeof v === 'string' && v.length > 0);
const suite = configured ? describe : describe.skip;

const EXPECTED_DATABASE = 'orqentra_resolve_registry_test';
const OWNER = 'orqentra_dev';

const ORG_A = '5e130000-0000-4000-8000-0000000000a1';
const ORG_B = '5e130000-0000-4000-8000-0000000000b2';
const A1 = '5e13c000-0000-4000-8000-0000000000a1';
const A2 = '5e13c000-0000-4000-8000-0000000000a2';
const B1 = '5e13c000-0000-4000-8000-0000000000b1';
const USER_A = '5e13f000-0000-4000-8000-0000000000a1';
const STALE = 'v1:' + '0'.repeat(64);

const ent = (n: number) => `ent_5e13e000-0000-4000-8000-${n.toString(16).padStart(12, '0')}`;
const aliasId = (n: number) => `5e13a000-0000-4000-8000-${n.toString(16).padStart(12, '0')}`;

function subject(overrides: Partial<EntitySubject> = {}): EntitySubject {
  return {
    organizationId: ORG_A,
    connectorId: A1,
    sourceSystem: 'odoo',
    sourceModel: 'res.partner',
    sourceId: '7',
    entityType: 'party',
    subjectName: 'Acme Trading',
    ...overrides,
  };
}

const digestOf = (s: EntitySubject, type: EntityType = s.entityType) =>
  subjectEvidenceDigest({
    organizationId: s.organizationId,
    connectorId: s.connectorId,
    sourceModel: s.sourceModel,
    sourceId: s.sourceId,
    registryEntityType: type,
    nameKey: entityNameKey(s.subjectName),
  });

const fingerprint = (org: string, type: EntityType, a: [string, string], b: [string, string]) =>
  proposalEvidenceFingerprint(org, type, { canonicalId: a[0], nameKey: entityNameKey(a[1]) }, { canonicalId: b[0], nameKey: entityNameKey(b[1]) });

suite('PgEntityRegistry — real PostgreSQL as orqentra_resolve (disposable)', () => {
  let owner: Pool;
  let resolverPool: Pool;
  let registry: PgEntityRegistry;

  const newResolverPool = (max = 4, overrides: Record<string, unknown> = {}) => {
    const pool = new Pool({
      host: env.host,
      port: Number(env.port),
      database: env.database,
      user: env.user,
      password: env.password,
      max,
      connectionTimeoutMillis: 5000,
      statement_timeout: 10_000,
      ...overrides,
    });
    pool.on('error', () => undefined);
    return pool;
  };

  const q = async (sql: string, params: unknown[] = []) => (await owner.query(sql, params)).rows;

  async function seedCanonical(id: string, name: string, type: EntityType = 'party', org = ORG_A, mergedInto?: string) {
    await q(
      `INSERT INTO entity_canonical (id, organization_id, name, name_key, type, status, merged_into_id, merged_at)
       VALUES ($1, $2, $3, $4, $5, $6, $7, $8)`,
      [id, org, name, entityNameKey(name), type, mergedInto ? 'merged' : 'active', mergedInto ?? null, mergedInto ? new Date() : null],
    );
  }

  async function seedAlias(id: string, canonical: string, s: EntitySubject, digest = digestOf(s)) {
    await q(
      `INSERT INTO entity_aliases (id, canonical_id, founding_canonical_id, organization_id, connector_id, source_system,
         source_model, source_id, confidence_score, link_method, subject_evidence_digest)
       VALUES ($1, $2, $2, $3, $4, $5, $6, $7, 1.0, 'created', $8)`,
      [id, canonical, s.organizationId, s.connectorId, s.sourceSystem, s.sourceModel, s.sourceId, digest],
    );
  }

  async function seedProposal(p: { id: string; src: string; tgt: string; alias: string; fp: string; status?: string; org?: string }) {
    const status = p.status ?? 'pending';
    const reviewed = status === 'approved' || status === 'rejected';
    const superseded = status === 'superseded';
    await q(
      `INSERT INTO entity_merge_proposals (id, organization_id, source_entity_id, target_entity_id, subject_alias_id,
         confidence_score, status, proposed_by, reviewed_by, reviewed_at, evidence_fingerprint, origin, superseded_at,
         superseded_reason)
       VALUES ($1, $2, $3, $4, $5, 0.8, $6, 'system', $7, $8, $9, 'canonical_birth', $10, $11)`,
      [p.id, p.org ?? ORG_A, p.src, p.tgt, p.alias, status, reviewed ? USER_A : null, reviewed ? new Date() : null, p.fp,
        superseded ? new Date() : null, superseded ? 'evidence_changed' : null],
    );
  }

  const proposals = (where = 'TRUE', params: unknown[] = []) =>
    q(`SELECT id, source_entity_id, target_entity_id, subject_alias_id, status, origin, proposed_by, evidence_type,
              evidence_fingerprint, confidence_score, superseded_reason, superseded_at, reviewed_by, reviewed_at
         FROM entity_merge_proposals WHERE ${where} ORDER BY created_at, id`, params);
  const rowImage = async (id: string) =>
    (await q(`SELECT to_jsonb(p)::text AS image FROM entity_merge_proposals p WHERE id = $1`, [id]))[0]?.image as string;
  const counts = async (org = ORG_A) =>
    (await q(
      `SELECT (SELECT count(*) FROM entity_canonical WHERE organization_id = $1)::int AS canonicals,
              (SELECT count(*) FROM entity_aliases WHERE organization_id = $1)::int AS aliases,
              (SELECT count(*) FROM entity_merge_proposals WHERE organization_id = $1)::int AS proposals`,
      [org],
    ))[0] as { canonicals: number; aliases: number; proposals: number };

  /** A pool wrapper that holds every caller at `sql` until `parties` callers arrived — a real, forced race. */
  function barrier(pool: Pool, sql: string, parties: number): EntityRegistryPool {
    let arrived = 0;
    let open!: () => void;
    const gate = new Promise<void>((r) => (open = r));
    return {
      async connect() {
        const client = await pool.connect();
        const wrapped = {
          async query(text: string, values?: unknown[]) {
            if (text === sql) {
              arrived += 1;
              if (arrived >= parties) open();
              await gate;
            }
            return client.query(text, values as unknown[]);
          },
          release: (destroy?: boolean) => client.release(destroy),
        };
        return wrapped as unknown as PoolClient;
      },
    };
  }

  beforeAll(async () => {
    expect(env.database).toBe(EXPECTED_DATABASE);
    expect(env.user).toBe('orqentra_resolve');
    owner = new Pool({ host: env.host, port: Number(env.port), database: env.database, user: OWNER, password: env.ownerPassword, max: 2 });
    owner.on('error', () => undefined);
    resolverPool = newResolverPool();
    registry = new PgEntityRegistry(resolverPool);

    await q(`INSERT INTO organizations (id, name, slug, region, plan_id)
             SELECT $1, 'Resolve Core Org A', 'resolve-core-a', 'eu-west', id FROM tenant_plans ORDER BY id LIMIT 1
             ON CONFLICT (id) DO NOTHING`, [ORG_A]);
    await q(`INSERT INTO organizations (id, name, slug, region, plan_id)
             SELECT $1, 'Resolve Core Org B', 'resolve-core-b', 'eu-west', id FROM tenant_plans ORDER BY id LIMIT 1
             ON CONFLICT (id) DO NOTHING`, [ORG_B]);
    await q(`INSERT INTO users (id, organization_id, email, role) VALUES ($1, $2, 'reviewer@resolve-core.invalid', 'admin')
             ON CONFLICT (id) DO NOTHING`, [USER_A, ORG_A]);
    const declaration = JSON.stringify([
      { event_type: 'sale_order_created', default_category: 'commercial', default_subcategory: 'sales', default_severity: 'info' },
    ]);
    for (const [id, org, ref] of [[A1, ORG_A, 'a1'], [A2, ORG_A, 'a2'], [B1, ORG_B, 'b1']]) {
      await q(`INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode, event_type_definitions)
               VALUES ($1, $2, 'erp', 'odoo', $3, 'polling', $4::jsonb) ON CONFLICT (id) DO NOTHING`,
        [id, org, `vault://resolve-core/${ref}`, declaration]);
    }
  });

  beforeEach(async () => {
    await q('TRUNCATE entity_merge_proposals, entity_aliases, entity_canonical');
  });

  afterAll(async () => {
    await resolverPool?.end();
    await owner?.end();
  });

  // ── Identity, posture, RLS ────────────────────────────────────────────────────────────────────────────────────

  it('runs as the literal orqentra_resolve: LOGIN, not superuser, no BYPASSRLS', async () => {
    const { rows } = await resolverPool.query(
      'SELECT current_user AS who, rolsuper, rolbypassrls FROM pg_roles WHERE rolname = current_user',
    );
    expect(rows).toEqual([{ who: 'orqentra_resolve', rolsuper: false, rolbypassrls: false }]);
  });

  it('RLS: with no tenant context the role sees nothing; org B never sees org A', async () => {
    await seedCanonical(ent(1), 'Acme Trading');
    await seedAlias(aliasId(1), ent(1), subject());
    const none = await resolverPool.query('SELECT count(*)::int AS n FROM entity_canonical');
    expect(none.rows[0].n).toBe(0);

    const client = await resolverPool.connect();
    try {
      await client.query('BEGIN');
      await client.query(ENTITY_REGISTRY_SQL.setTenant, [ORG_B]);
      const b = await client.query('SELECT count(*)::int AS n FROM entity_canonical');
      const aliases = await client.query('SELECT count(*)::int AS n FROM entity_aliases');
      expect([b.rows[0].n, aliases.rows[0].n]).toEqual([0, 0]);
      await client.query('ROLLBACK');
    } finally {
      client.release();
    }
    expect(await registry.findExact(subject({ organizationId: ORG_B, connectorId: B1 }))).toBeNull();
  });

  it('the tenant context is transaction-local: the pooled connection carries none afterwards', async () => {
    const single = newResolverPool(1);
    try {
      await new PgEntityRegistry(single).resolve(subject());
      const { rows } = await single.query("SELECT coalesce(current_setting('app.current_organization_id', true), '') AS org");
      expect(rows[0].org).toBe('');
    } finally {
      await single.end();
    }
  });

  it('same connector-local model / source id in two organizations → two isolated canonicals', async () => {
    const a = await registry.resolve(subject());
    const b = await registry.resolve(subject({ organizationId: ORG_B, connectorId: B1 }));
    expect(a.resolution.canonicalId).not.toBe(b.resolution.canonicalId);
    expect(b.resolution.decision).toBe('created'); // org A's identical name is invisible: no auto-link across tenants
    expect(await counts(ORG_A)).toMatchObject({ canonicals: 1, aliases: 1 });
    expect(await counts(ORG_B)).toMatchObject({ canonicals: 1, aliases: 1 });
  });

  it('a subject naming another tenant\'s connector is refused by the tenant-safe FK — nothing persists', async () => {
    const error = await registry.resolve(subject({ organizationId: ORG_B, connectorId: A1 })).catch((e) => e);
    expect(error).toBeInstanceOf(EntityRegistryFailure);
    expect(error).toMatchObject({ failure: 'statement', sqlState: '23503' });
    expect(await counts(ORG_B)).toEqual({ canonicals: 0, aliases: 0, proposals: 0 });
  });

  // ── Canonical birth ─────────────────────────────────────────────────────────────────────────────────────────

  it('birth below threshold: ent_<uuidv4> canonical (raw name, name_key, type) + created alias + digest', async () => {
    const s = subject({ subjectName: '  Zeta  PUMPS ' });
    const { resolution } = await registry.resolve(s);
    expect(resolution).toMatchObject({ status: 'new', method: 'proposed', decision: 'created', proposal: 'none', canonicalType: 'party' });
    expect(resolution.canonicalId).toMatch(/^ent_[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);

    const [canonical] = await q('SELECT id, name, name_key, type, status FROM entity_canonical');
    expect(canonical).toEqual({ id: resolution.canonicalId, name: '  Zeta  PUMPS ', name_key: 'zeta pumps', type: 'party', status: 'active' });
    const [alias] = await q('SELECT * FROM entity_aliases');
    expect(alias).toMatchObject({
      canonical_id: resolution.canonicalId,
      founding_canonical_id: resolution.canonicalId,
      organization_id: ORG_A,
      connector_id: A1,
      source_system: 'odoo',
      source_model: 'res.partner',
      source_id: '7',
      confidence_score: 1,
      link_method: 'created',
      subject_evidence_digest: digestOf(s),
    });
    expect(await counts()).toEqual({ canonicals: 1, aliases: 1, proposals: 0 });
  });

  it('a retrieved candidate scoring below 0.75 is a NEW canonical (pg_trgm retrieves it; Jaro-Winkler decides)', async () => {
    await seedCanonical(ent(1), 'Acme Trading');
    expect((await registry.findCandidates(ORG_A, 'party', 'trading acme')).map((c) => c.id)).toEqual([ent(1)]);
    const { resolution } = await registry.resolve(subject({ connectorId: A2, subjectName: 'Trading Acme' }));
    expect(resolution.decision).toBe('created');
    expect(await counts()).toMatchObject({ canonicals: 2, proposals: 0 });
  });

  it('pg_trgm is NOT the final scorer: the trigram-best candidate loses to the Jaro-Winkler-best one', async () => {
    await seedCanonical(ent(1), 'Trading Acme'); // trigram similarity 1.0 to "acme trading", Jaro-Winkler 0.67
    await seedCanonical(ent(2), 'Acme Trading GmbH'); // trigram lower, Jaro-Winkler 0.94
    const retrieved = await registry.findCandidates(ORG_A, 'party', 'acme trading');
    expect(retrieved.map((c) => c.id)).toEqual([ent(1), ent(2)]);
    expect(rankCandidates('acme trading', retrieved).map((c) => c.id)).toEqual([ent(2), ent(1)]);

    const { resolution } = await registry.resolve(subject({ connectorId: A2 }));
    expect(resolution).toMatchObject({ decision: 'auto_linked', canonicalId: ent(2) });
  });

  it('proposal band: new canonical + alias + ONE attributed pending canonical_birth proposal', async () => {
    await seedCanonical(ent(1), 'Acme Traders');
    const { resolution } = await registry.resolve(subject());
    expect(resolution).toMatchObject({ status: 'unresolved', method: 'proposed', decision: 'created_with_proposal', proposal: 'created' });

    const [alias] = await q('SELECT id FROM entity_aliases WHERE source_id = $1', ['7']);
    const rows = await proposals();
    expect(rows).toHaveLength(1);
    expect(rows[0]).toMatchObject({
      source_entity_id: resolution.canonicalId,
      target_entity_id: ent(1),
      subject_alias_id: alias.id,
      status: 'pending',
      origin: 'canonical_birth',
      proposed_by: 'system',
      evidence_type: 'name_similarity',
      evidence_fingerprint: fingerprint(ORG_A, 'party', [resolution.canonicalId, 'Acme Trading'], [ent(1), 'Acme Traders']),
      confidence_score: 0.9,
    });
  });

  // ── Auto-link and its safety rules ──────────────────────────────────────────────────────────────────────────

  it('auto-link across connectors: an alias to the existing canonical, no canonical, no proposal', async () => {
    await seedCanonical(ent(1), 'Acme Trading');
    await seedAlias(aliasId(1), ent(1), subject({ sourceId: '1' }));
    const s = subject({ connectorId: A2, sourceId: '55', subjectName: 'Acme Trading GmbH' });
    const { resolution } = await registry.resolve(s);
    expect(resolution).toMatchObject({ canonicalId: ent(1), status: 'resolved', method: 'fuzzy', decision: 'auto_linked', canonicalName: 'Acme Trading' });
    expect(resolution.similarity).toBeCloseTo(0.9411764705882353, 12);

    const [alias] = await q('SELECT * FROM entity_aliases WHERE connector_id = $1', [A2]);
    expect(alias).toMatchObject({ canonical_id: ent(1), founding_canonical_id: ent(1), link_method: 'auto_linked', subject_evidence_digest: digestOf(s) });
    expect(await counts()).toEqual({ canonicals: 1, aliases: 2, proposals: 0 });
  });

  it('same-connector distinctness: an identical name from the SAME connector is a proposal, never a link', async () => {
    await seedCanonical(ent(1), 'Acme Trading');
    await seedAlias(aliasId(1), ent(1), subject({ sourceId: '1' }));
    const { resolution } = await registry.resolve(subject({ sourceId: '2' }));
    expect(resolution).toMatchObject({ decision: 'created_with_proposal' });
    expect(resolution.canonicalId).not.toBe(ent(1));
    expect(await proposals()).toEqual([expect.objectContaining({ target_entity_id: ent(1), confidence_score: 1 })]);
  });

  it('high-score tie: two candidates at 1.0 → proposal against the lowest id, never an arbitrary link', async () => {
    await seedCanonical(ent(9), 'Acme Trading'); // inserted first: physical order is not the tie-break
    await seedCanonical(ent(3), 'Acme Trading');
    const { resolution } = await registry.resolve(subject({ connectorId: A2 }));
    expect(resolution.decision).toBe('created_with_proposal');
    expect((await proposals()).map((p) => p.target_entity_id)).toEqual([ent(3)]);
  });

  it('never fuzzy-matches across entity types', async () => {
    await seedCanonical(ent(1), 'Acme Trading', 'product');
    await seedCanonical(ent(2), 'Acme Trading', 'person');
    const { resolution } = await registry.resolve(subject({ connectorId: A2 }));
    expect(resolution.decision).toBe('created');
    expect(await counts()).toMatchObject({ canonicals: 3, proposals: 0 });
  });

  // ── Exact identity ──────────────────────────────────────────────────────────────────────────────────────────

  it('exact hit from PostgreSQL (no cache involved): same canonical, no fuzzy work, no new row', async () => {
    const first = await registry.resolve(subject());
    const again = await registry.resolve(subject({ subjectName: 'ACME   trading' })); // same key → same evidence
    expect(again.resolution).toMatchObject({ canonicalId: first.resolution.canonicalId, status: 'resolved', method: 'exact', decision: 'exact_db', reevaluation: null });
    expect(await counts()).toEqual({ canonicals: 1, aliases: 1, proposals: 0 });
  });

  it('identity is (org, connector, model, source id): a different connector or model is a different identity', async () => {
    const base = await registry.resolve(subject({ subjectName: 'Zeta Pumps' }));
    const otherModel = await registry.resolve(subject({ sourceModel: 'product.template', entityType: 'product', subjectName: 'Zeta Pumps' }));
    expect(otherModel.resolution.canonicalId).not.toBe(base.resolution.canonicalId);
    expect(otherModel.resolution.decision).toBe('created'); // other type: no fuzzy link either
    expect((await registry.findExact(subject({ connectorId: A2 })))).toBeNull();
    expect((await registry.findExact(subject()))?.canonicalId).toBe(base.resolution.canonicalId);
    // Same source_system on a second instance: its own alias (here auto-linked by name, distinct alias row).
    const sameSystem = await registry.resolve(subject({ connectorId: A2, subjectName: 'Zeta Pumps' }));
    expect(sameSystem.resolution.decision).toBe('auto_linked');
    expect(await counts()).toMatchObject({ aliases: 3 });
  });

  it('a merged canonical resolves to its one-hop active survivor', async () => {
    await seedCanonical(ent(1), 'Acme Trading');
    await seedCanonical(ent(2), 'Acme Trading Old', 'party', ORG_A, ent(1));
    const s = subject({ sourceId: '70' });
    await seedAlias(aliasId(2), ent(2), s, digestOf(s));
    const { resolution } = await registry.resolve(s);
    expect(resolution).toMatchObject({ canonicalId: ent(1), canonicalName: 'Acme Trading', decision: 'exact_db' });
    expect(await registry.findExact(s)).toMatchObject({ canonicalId: ent(1), aliasId: aliasId(2) });
  });

  it('an infrastructure failure is NEVER a miss: bad credentials and a failing lookup THROW and create nothing', async () => {
    const bad = newResolverPool(1, { password: 'not-the-password' });
    try {
      const error = await new PgEntityRegistry(bad).resolve(subject()).catch((e) => e);
      expect(error).toMatchObject({ failure: 'connect' });
    } finally {
      await bad.end();
    }
    const failing: EntityRegistryPool = {
      async connect() {
        const client = await resolverPool.connect();
        return {
          query: (text: string, values?: unknown[]) =>
            text === ENTITY_REGISTRY_SQL.exactLookup
              ? Promise.reject(Object.assign(new Error('canceling statement due to statement timeout'), { code: '57014' }))
              : client.query(text, values as unknown[]),
          release: (d?: boolean) => client.release(d),
        } as unknown as PoolClient;
      },
    };
    const error = await new PgEntityRegistry(failing).resolve(subject()).catch((e) => e);
    expect(error).toMatchObject({ failure: 'statement', sqlState: '57014' });
    expect(await counts()).toEqual({ canonicals: 0, aliases: 0, proposals: 0 });
  });

  // ── The candidate bound ─────────────────────────────────────────────────────────────────────────────────────

  it('candidate retrieval is bounded to 50, tenant-, type- and status-filtered, in deterministic pg_trgm order', async () => {
    for (let i = 1; i <= 60; i++) await seedCanonical(ent(100 + i), `Acme Trading ${String(i).padStart(2, '0')}${'x'.repeat(i % 7)}`);
    for (let i = 1; i <= 5; i++) await seedCanonical(ent(300 + i), `Acme Trading ${i}`, 'party', ORG_B);
    for (let i = 1; i <= 5; i++) await seedCanonical(ent(400 + i), `Acme Trading ${i}`, 'product');
    for (let i = 1; i <= 3; i++) await seedCanonical(ent(500 + i), `Acme Trading ${i}`, 'party', ORG_A, ent(101));

    const rows = await registry.findCandidates(ORG_A, 'party', 'acme trading');
    expect(rows).toHaveLength(50);
    const ids = rows.map((r) => r.id);
    expect(ids.every((id) => id >= ent(101) && id <= ent(160))).toBe(true);

    // Independent reference: the whole active org-A party set, scored by pg_trgm, sorted (similarity DESC, id ASC).
    const all = await q(
      `SELECT id, similarity(name_key, 'acme trading') AS s FROM entity_canonical
        WHERE organization_id = $1 AND type = 'party' AND status = 'active'`, [ORG_A]);
    const expected = all
      .sort((x, y) => (y.s !== x.s ? y.s - x.s : x.id < y.id ? -1 : 1))
      .slice(0, 50)
      .map((r) => r.id);
    expect(ids).toEqual(expected);

    const excluded = await registry.findCandidates(ORG_A, 'party', 'acme trading', ids[0]);
    expect(excluded.map((r) => r.id)).not.toContain(ids[0]);
    expect(excluded).toHaveLength(50);
  });

  // ── Concurrency and redelivery ─────────────────────────────────────────────────────────────────────────────

  it('two workers, one new identity: one alias, one canonical, one answer; the loser rolled back and retried once', async () => {
    const pool = newResolverPool(4);
    try {
      const raced = barrier(pool, ENTITY_REGISTRY_SQL.insertCanonical, 2);
      const [x, y] = await Promise.all([new PgEntityRegistry(raced).resolve(subject()), new PgEntityRegistry(raced).resolve(subject())]);
      expect(x.resolution.canonicalId).toBe(y.resolution.canonicalId);
      expect([x.resolution.decision, y.resolution.decision].sort()).toEqual(['created', 'exact_db']);
      expect(await counts()).toEqual({ canonicals: 1, aliases: 1, proposals: 0 }); // no orphan canonical
    } finally {
      await pool.end();
    }
  });

  it('redelivery after a committed proposal birth takes the exact path: same canonical, no second proposal', async () => {
    await seedCanonical(ent(1), 'Acme Traders');
    const first = await registry.resolve(subject());
    const replay = await registry.resolve(subject());
    expect(replay.resolution).toMatchObject({ canonicalId: first.resolution.canonicalId, decision: 'exact_db', status: 'resolved' });
    expect(await counts()).toEqual({ canonicals: 2, aliases: 1, proposals: 1 });
  });

  // ── Evidence change (D-S13-16 / D-S13-17) ──────────────────────────────────────────────────────────────────

  describe('evidence-change re-evaluation', () => {
    const S = ent(1); // the subject canonical
    const A = ent(2); // "Acme Traders"
    const B = ent(3); // "Blue Harbor Foods"
    const T = ent(4); // an unrelated canonical with its own alias Y
    const X = aliasId(1);
    const Y = aliasId(2);
    const x = subject();
    const fpSA = fingerprint(ORG_A, 'party', [S, 'Acme Trading'], [A, 'Acme Traders']);

    beforeEach(async () => {
      await seedCanonical(S, 'Acme Trading');
      await seedCanonical(A, 'Acme Traders');
      await seedCanonical(B, 'Blue Harbor Foods');
      await seedCanonical(T, 'Orion Metals');
      await seedAlias(X, S, x);
      await seedAlias(Y, T, subject({ connectorId: A2, sourceId: '99', subjectName: 'Orion Metals' }));
      await seedProposal({ id: 'aaaaaaaa-0000-4000-8000-0000000000e1', src: T, tgt: A, alias: Y, fp: 'v1:' + 'b'.repeat(64) });
      await seedProposal({ id: 'aaaaaaaa-0000-4000-8000-0000000000e2', src: T, tgt: B, alias: Y, fp: 'v1:' + 'c'.repeat(64), status: 'approved' });
      await seedProposal({ id: 'aaaaaaaa-0000-4000-8000-0000000000e3', src: A, tgt: B, alias: Y, fp: 'v1:' + 'd'.repeat(64), status: 'superseded' });
    });

    const unrelated = () => Promise.all(['e1', 'e2', 'e3'].map((s) => rowImage(`aaaaaaaa-0000-4000-8000-0000000000${s}`)));
    const digestOfX = async () => (await q('SELECT subject_evidence_digest AS d FROM entity_aliases WHERE id = $1', [X]))[0].d;

    it('different candidate: P1 (S↔A) superseded(evidence_changed), exactly one P2 (S↔B); other aliases untouched', async () => {
      await seedProposal({ id: 'aaaaaaaa-0000-4000-8000-0000000000f1', src: S, tgt: A, alias: X, fp: fpSA });
      const before = await unrelated();
      const renamed = subject({ subjectName: 'Green Harbor Foods' });

      const { resolution } = await registry.resolve(renamed);
      expect(resolution).toMatchObject({ canonicalId: S, status: 'resolved', method: 'exact', reevaluation: 'reevaluated_proposal', proposal: 'created', supersededPendingProposal: true });

      const mine = await proposals('subject_alias_id = $1', [X]);
      expect(mine).toHaveLength(2);
      expect(mine[0]).toMatchObject({ target_entity_id: A, status: 'superseded', superseded_reason: 'evidence_changed', reviewed_by: null, reviewed_at: null });
      expect(mine[0].superseded_at).not.toBeNull();
      expect(mine[1]).toMatchObject({
        source_entity_id: S, target_entity_id: B, status: 'pending', origin: 'evidence_change',
        evidence_fingerprint: fingerprint(ORG_A, 'party', [S, 'Green Harbor Foods'], [B, 'Blue Harbor Foods']),
      });
      expect(await digestOfX()).toBe(digestOf(renamed));
      expect(await unrelated()).toEqual(before);
      expect((await q("SELECT count(*)::int AS n FROM entity_merge_proposals WHERE subject_alias_id = $1 AND status = 'pending'", [X]))[0].n).toBe(1);
    });

    it('same pair, new evidence, pending P1 → P1 superseded, one P2 pending for the same pair', async () => {
      await seedProposal({ id: 'aaaaaaaa-0000-4000-8000-0000000000f1', src: S, tgt: A, alias: X, fp: fpSA });
      const renamed = subject({ subjectName: 'Acme Trading Inc' });
      await registry.resolve(renamed);
      const mine = await proposals('subject_alias_id = $1', [X]);
      expect(mine.map((p) => [p.target_entity_id, p.status])).toEqual([[A, 'superseded'], [A, 'pending']]);
      expect(mine[1].evidence_fingerprint).toBe(fingerprint(ORG_A, 'party', [S, 'Acme Trading Inc'], [A, 'Acme Traders']));
    });

    it('same pair, new evidence, REJECTED P1 → P1 byte-identical, exactly one new pending (reopen)', async () => {
      await seedProposal({ id: 'aaaaaaaa-0000-4000-8000-0000000000f1', src: S, tgt: A, alias: X, fp: fpSA, status: 'rejected' });
      const rejected = await rowImage('aaaaaaaa-0000-4000-8000-0000000000f1');
      await registry.resolve(subject({ subjectName: 'Acme Trading Inc' }));
      expect(await rowImage('aaaaaaaa-0000-4000-8000-0000000000f1')).toBe(rejected);
      const pending = await proposals("subject_alias_id = $1 AND status = 'pending'", [X]);
      expect(pending).toHaveLength(1);
      expect(pending[0].target_entity_id).toBe(A);
    });

    it('U1: rejected with the SAME evidence → suppressed, rejected row untouched, digest still advances', async () => {
      await q('UPDATE entity_aliases SET subject_evidence_digest = $1 WHERE id = $2', [STALE, X]);
      await seedProposal({ id: 'aaaaaaaa-0000-4000-8000-0000000000f1', src: A, tgt: S, alias: X, fp: fpSA, status: 'rejected' });
      const rejected = await rowImage('aaaaaaaa-0000-4000-8000-0000000000f1');
      const { resolution } = await registry.resolve(x);
      expect(resolution).toMatchObject({ reevaluation: 'reevaluated_proposal_not_inserted', proposal: 'suppressed' });
      expect(await proposals('subject_alias_id = $1', [X])).toHaveLength(1);
      expect(await rowImage('aaaaaaaa-0000-4000-8000-0000000000f1')).toBe(rejected);
      expect(await digestOfX()).toBe(digestOf(x));
    });

    it('U2 conservative limit: another alias holds the pair\'s pending row → X gets none, is not linked, Y untouched', async () => {
      const Z = aliasId(3);
      await seedAlias(Z, S, subject({ connectorId: A2, sourceId: '31' }));
      await seedProposal({ id: 'aaaaaaaa-0000-4000-8000-0000000000d1', src: S, tgt: A, alias: Z, fp: 'v1:' + 'e'.repeat(64) });
      const zRow = await rowImage('aaaaaaaa-0000-4000-8000-0000000000d1');
      const { resolution } = await registry.resolve(subject({ subjectName: 'Acme Trading Inc' }));
      expect(resolution).toMatchObject({ canonicalId: S, reevaluation: 'reevaluated_proposal_not_inserted', proposal: 'suppressed' });
      expect(await proposals('subject_alias_id = $1', [X])).toEqual([]);
      expect(await rowImage('aaaaaaaa-0000-4000-8000-0000000000d1')).toBe(zRow);
      expect((await q('SELECT canonical_id FROM entity_aliases WHERE id = $1', [X]))[0].canonical_id).toBe(S);
    });

    it('auto-link band on re-evaluation: P1 superseded, NO replacement, the alias is NOT re-pointed', async () => {
      await seedProposal({ id: 'aaaaaaaa-0000-4000-8000-0000000000f1', src: S, tgt: B, alias: X, fp: 'v1:' + 'f'.repeat(64) });
      const { resolution } = await registry.resolve(subject({ subjectName: 'Acme Traders.' }));
      expect(resolution).toMatchObject({ canonicalId: S, reevaluation: 'reevaluated_autolink_band', proposal: 'none', supersededPendingProposal: true });
      expect((await q('SELECT canonical_id, founding_canonical_id FROM entity_aliases WHERE id = $1', [X]))[0]).toEqual({ canonical_id: S, founding_canonical_id: S });
      expect(await proposals("status = 'pending' AND subject_alias_id = $1", [X])).toEqual([]);
    });

    it('below-band re-evaluation: P1 superseded and nothing replaces it', async () => {
      await seedProposal({ id: 'aaaaaaaa-0000-4000-8000-0000000000f1', src: S, tgt: A, alias: X, fp: fpSA });
      const { resolution } = await registry.resolve(subject({ subjectName: 'Zeta Pumps' }));
      expect(resolution.reevaluation).toBe('reevaluated_new_band');
      expect((await proposals('subject_alias_id = $1', [X])).map((p) => p.status)).toEqual(['superseded']);
    });

    it('same effective evidence (a replay, or a case / whitespace-only rename) re-evaluates nothing', async () => {
      await seedProposal({ id: 'aaaaaaaa-0000-4000-8000-0000000000f1', src: S, tgt: A, alias: X, fp: fpSA });
      const before = await proposals();
      const { resolution } = await registry.resolve(subject({ subjectName: '  ACME trading ' }));
      expect(resolution).toMatchObject({ decision: 'exact_db', reevaluation: null });
      expect(await proposals()).toEqual(before);

      await registry.resolve(subject({ subjectName: 'Acme Trading Inc' }));
      const after = await proposals();
      await registry.resolve(subject({ subjectName: 'Acme Trading Inc' }));
      expect(await proposals()).toEqual(after);
    });

    it('a merged ancestor of the subject is never proposed against it', async () => {
      const M = ent(9);
      await seedCanonical(M, 'Acme Trading Old', 'party', ORG_A, S);
      await registry.resolve(subject({ subjectName: 'Acme Trading Old' }));
      const rows = await proposals();
      expect(rows.filter((p) => p.source_entity_id === M || p.target_entity_id === M)).toEqual([]);
      expect(rows.filter((p) => p.source_entity_id === p.target_entity_id)).toEqual([]);
    });

    it('two workers observing the same change: serialized by the alias lock, exactly one proposal', async () => {
      await q('UPDATE entity_aliases SET subject_evidence_digest = $1 WHERE id = $2', [STALE, X]);
      const pool = newResolverPool(4);
      try {
        const raced = barrier(pool, ENTITY_REGISTRY_SQL.lockAlias, 2);
        const results = await Promise.all([new PgEntityRegistry(raced).resolve(x), new PgEntityRegistry(raced).resolve(x)]);
        expect(results.map((r) => r.resolution.reevaluation).sort()).toEqual(['evidence_unchanged', 'reevaluated_proposal']);
        expect(await proposals("subject_alias_id = $1 AND status = 'pending'", [X])).toHaveLength(1);
      } finally {
        await pool.end();
      }
    });

    it('two aliases racing for the same pair: U2 keeps exactly one pending row', async () => {
      const Z = aliasId(3);
      const z = subject({ connectorId: A2, sourceId: '31', subjectName: 'Acme Trading Inc' });
      await seedAlias(Z, S, z, STALE);
      await q('UPDATE entity_aliases SET subject_evidence_digest = $1 WHERE id = $2', [STALE, X]);
      const pool = newResolverPool(4);
      try {
        const raced = barrier(pool, ENTITY_REGISTRY_SQL.insertProposal, 2);
        const results = await Promise.all([new PgEntityRegistry(raced).resolve(x), new PgEntityRegistry(raced).resolve(z)]);
        expect(results.map((r) => r.resolution.proposal).sort()).toEqual(['created', 'suppressed']);
        expect(await proposals("status = 'pending' AND (subject_alias_id = $1 OR subject_alias_id = $2)", [X, Z])).toHaveLength(1);
      } finally {
        await pool.end();
      }
    });

    it('terminal history is never modified by any of it', async () => {
      const before = await Promise.all([rowImage('aaaaaaaa-0000-4000-8000-0000000000e2'), rowImage('aaaaaaaa-0000-4000-8000-0000000000e3')]);
      await registry.resolve(subject({ subjectName: 'Green Harbor Foods' }));
      await registry.resolve(subject({ subjectName: 'Acme Traders.' }));
      await registry.resolve(subject({ subjectName: 'Zeta Pumps' }));
      expect(await Promise.all([rowImage('aaaaaaaa-0000-4000-8000-0000000000e2'), rowImage('aaaaaaaa-0000-4000-8000-0000000000e3')])).toEqual(before);
    });
  });
});

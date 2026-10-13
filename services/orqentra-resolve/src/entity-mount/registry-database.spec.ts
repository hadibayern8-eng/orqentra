import { readFileSync } from 'fs';
import { resolve } from 'path';
import { ResolveStartupError } from '../config/resolve-env';
import {
  assertRegistryDatabasePosture,
  REGISTRY_POOL_LIMITS,
  REGISTRY_POSTURE_SQL,
  RESOLVER_COLUMN_MATRIX,
  V044_COLUMNS,
  V044_INDEXES,
} from './registry-database';

/** S13-4 — the startup posture / frozen-V044 contract check, driven without a server. */

const GRANTS = resolve(__dirname, '../../../../infra/docker/postgres/operator/orqentra_resolve_grants.sql');
const V044 = resolve(__dirname, '../../../../migrations/postgresql/V044__entity_registry_authority.sql');

const good = (): Record<string, unknown> => ({
  session_user: 'orqentra_resolve',
  current_user: 'orqentra_resolve',
  rolcanlogin: true,
  rolsuper: false,
  rolbypassrls: false,
  rolinherit: false,
  rolcreatedb: false,
  rolcreaterole: false,
  rolreplication: false,
  memberships: 0,
  schema_create: false,
  column_privileges: RESOLVER_COLUMN_MATRIX.join(';'),
  destructive_privileges: 0,
  other_relation_privileges: 0,
  v044_columns: V044_COLUMNS.length,
  alias_identity_key: true,
  v044_indexes: V044_INDEXES.length,
  transition_guard: true,
  pg_trgm: true,
  routing_authority: true,
  rls_forced_tables: 4,
});
const db = (row: Record<string, unknown> | undefined) => ({ query: jest.fn().mockResolvedValue({ rows: row ? [row] : [] }) });

describe('RESOLVER_COLUMN_MATRIX is the committed S13-2 grant matrix', () => {
  it('equals the RESOLVER COLUMN MATRIX block of orqentra_resolve_grants.sql exactly', () => {
    const text = readFileSync(GRANTS, 'utf8');
    const block = text.slice(text.indexOf('-- BEGIN RESOLVER COLUMN MATRIX'), text.indexOf('-- END RESOLVER COLUMN MATRIX'));
    const grouped = new Map<string, string[]>();
    for (const m of block.matchAll(/\('(\w+)', '(\w+)', '(\w+)'\)/g)) {
      const key = `${m[1]}.${m[3]}`;
      grouped.set(key, [...(grouped.get(key) ?? []), m[2]]);
    }
    const derived = [...grouped.entries()].map(([k, cols]) => `${k}:${cols.sort().join(',')}`).sort();
    expect(derived).toEqual([...RESOLVER_COLUMN_MATRIX]);
  });

  it('S12-G3: the V045 artifacts the check requires are what V045 creates, and the route grant is SELECT on three columns', () => {
    const v045 = readFileSync(resolve(__dirname, '../../../../migrations/postgresql/V045__organization_graph_routing_authority.sql'), 'utf8');
    expect(v045).toContain('CREATE TRIGGER organization_graph_routing_guard\n');
    expect(v045).toContain('CREATE TRIGGER organization_graph_routing_establish\n');
    expect(v045).toContain('ALTER TABLE public.organization_graph_routing FORCE ROW LEVEL SECURITY;');
    expect(RESOLVER_COLUMN_MATRIX.filter((m) => m.startsWith('organization_graph_routing.'))).toEqual([
      'organization_graph_routing.SELECT:effective_engine,organization_id,routing_state',
    ]);
    const grants = readFileSync(GRANTS, 'utf8');
    expect(grants).toContain('GRANT SELECT (organization_id, effective_engine, routing_state)\n    ON TABLE public.organization_graph_routing TO orqentra_resolve;');
    expect(grants).not.toMatch(/GRANT (INSERT|UPDATE|DELETE)[^;]*organization_graph_routing/);
  });

  it('the V044 artifacts the check requires are what the frozen V044 creates', () => {
    const v044 = readFileSync(V044, 'utf8');
    for (const index of V044_INDEXES) expect(v044).toContain(`CREATE${index.includes('trgm') ? '' : ' UNIQUE'} INDEX ${index}`);
    expect(v044).toContain('entity_aliases_source_identity_key');
    expect(v044).toContain('CREATE TRIGGER entity_merge_proposal_guard_transition');
    for (const column of V044_COLUMNS) expect(v044).toContain(`ADD COLUMN ${column.split('.')[1]} `);
  });
});

describe('REGISTRY_POSTURE_SQL', () => {
  it('reads only catalogs: no flyway table, no DML, no DDL, every list bound as a parameter', () => {
    const code = REGISTRY_POSTURE_SQL.replace(/'[^']*'/g, "''");
    expect(code).not.toMatch(/flyway_schema_history|\b(INSERT|UPDATE|DELETE|TRUNCATE|CREATE|ALTER|DROP|GRANT|REVOKE)\b/);
    expect(REGISTRY_POSTURE_SQL).toContain('unnest($1::text[])');
    expect(REGISTRY_POSTURE_SQL).toContain('ANY($2::text[])');
  });

  it('the pool is bounded and names its application', () => {
    expect(REGISTRY_POOL_LIMITS).toEqual({ max: 5, connectionTimeoutMillis: 3000, statementTimeoutMillis: 5000, idleTimeoutMillis: 30_000 });
  });
});

describe('assertRegistryDatabasePosture', () => {
  it('accepts exactly the approved posture on a V044 database', async () => {
    const d = db(good());
    await expect(assertRegistryDatabasePosture(d)).resolves.toBeUndefined();
    expect(d.query).toHaveBeenCalledWith(REGISTRY_POSTURE_SQL, [[...V044_COLUMNS], [...V044_INDEXES]]);
  });

  it.each([
    ['another login', { session_user: 'orqentra_dev', current_user: 'orqentra_dev' }, 'session_user'],
    ['SUPERUSER', { rolsuper: true }, 'NOSUPERUSER'],
    ['BYPASSRLS', { rolbypassrls: true }, 'NOBYPASSRLS'],
    ['INHERIT', { rolinherit: true }, 'NOINHERIT'],
    ['a membership', { memberships: 1 }, 'memberships'],
    ['overbroad column grant', { column_privileges: RESOLVER_COLUMN_MATRIX.join(';') + ';entity_aliases.UPDATE:canonical_id' }, 'column matrix'],
    ['grants not applied', { column_privileges: '' }, 'column matrix'],
    ['DELETE on an entity table', { destructive_privileges: 1 }, 'DELETE'],
    ['another table readable', { other_relation_privileges: 2 }, 'other relation'],
    ['a V043 database (no V044 columns)', { v044_columns: 0, alias_identity_key: false, v044_indexes: 0, transition_guard: false }, 'V044 entity columns'],
    ['no transition guard', { transition_guard: false }, 'transition guard'],
    ['no pg_trgm', { pg_trgm: false }, 'pg_trgm'],
    ['RLS not forced', { rls_forced_tables: 2 }, 'RLS'],
    ['S12-G3: RLS not forced on the graph route', { rls_forced_tables: 3 }, 'graph route'],
    ['S12-G3: a V044-only database (no V045 routing authority)', { routing_authority: false }, 'V045 graph routing authority'],
    ['S12-G3: graph route INSERT granted', { column_privileges: RESOLVER_COLUMN_MATRIX.join(';') + ';organization_graph_routing.INSERT:organization_id' }, 'column matrix'],
    ['S12-G3: graph route UPDATE granted', { column_privileges: RESOLVER_COLUMN_MATRIX.join(';') + ';organization_graph_routing.UPDATE:effective_engine' }, 'column matrix'],
    ['S12-G3: the Vault reference readable', { column_privileges: RESOLVER_COLUMN_MATRIX.join(';').replace('effective_engine,organization_id,routing_state', 'effective_engine,neo4j_credential_ref,organization_id,routing_state') }, 'column matrix'],
    ['S12-G3: graph route read not granted', { column_privileges: RESOLVER_COLUMN_MATRIX.filter((m) => !m.startsWith('organization_graph_routing.')).join(';') }, 'column matrix'],
  ])('refuses %s', async (_label, change, property) => {
    const error = await assertRegistryDatabasePosture(db({ ...good(), ...change })).catch((e) => e);
    expect(error).toBeInstanceOf(ResolveStartupError);
    expect(error.message).toContain(property);
  });

  it('a connection / query failure is a refusal that never surfaces the driver text', async () => {
    const error = await assertRegistryDatabasePosture({ query: jest.fn().mockRejectedValue(new Error('password authentication failed for user "x" at 10.0.0.9')) }).catch((e) => e);
    expect(error).toBeInstanceOf(ResolveStartupError);
    expect(error.message).not.toMatch(/password|10\.0\.0\.9/);
  });

  it('no role row is a refusal', async () => {
    await expect(assertRegistryDatabasePosture(db(undefined))).rejects.toBeInstanceOf(ResolveStartupError);
  });
});

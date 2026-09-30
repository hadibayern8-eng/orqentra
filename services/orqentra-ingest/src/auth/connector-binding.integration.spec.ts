import { generateKeyPairSync, randomUUID } from 'node:crypto';
import { Pool, PoolClient } from 'pg';
import { sign as jwtSign } from 'jsonwebtoken';
import {
  ConnectorBinder,
  ConnectorBindingRejection,
  ConnectorBindingResult,
} from './connector-binding';
import {
  CONNECTOR_BINDING_SQL,
  ConnectorBindingPool,
  PgConnectorBindingLookup,
} from './pg-connector-binding-lookup';
import { ServiceTokenVerifier, VerifiedServicePrincipal } from './service-token-verifier';

/**
 * Item 12, S3b — REAL PostgreSQL, REAL RLS, the REAL restricted role.
 *
 * Runs only under scripts/test-ingest-binding-rls-harness.ps1, which starts a THROWAWAY PostgreSQL
 * cluster in its own container, applies the repository's Flyway chain V001 → V040, creates the
 * literal `orqentra_ingest` role out-of-band exactly as an operator would, applies the committed
 * S2 grant script UNMODIFIED, seeds the fixture below, and hands this suite a DIRECT LOGIN as that
 * role. No SET ROLE, no owner connection, no BYPASSRLS anywhere in this file. Without the harness
 * the suite is skipped — it never falls back to any other database.
 *
 * Every binding assertion goes through the production ConnectorBinder and PgConnectorBindingLookup.
 * Raw SQL appears only where the question is about PostgreSQL itself (posture, privileges, what a
 * reused connection can still see).
 */

const env = {
  host: process.env.INGEST_BINDING_RLS_HOST,
  port: process.env.INGEST_BINDING_RLS_PORT,
  database: process.env.INGEST_BINDING_RLS_DATABASE,
  user: process.env.INGEST_BINDING_RLS_USER,
  password: process.env.INGEST_BINDING_RLS_PASSWORD,
};
const configured = Object.values(env).every((v) => typeof v === 'string' && v.length > 0);

const EXPECTED_DATABASE = 'orqentra_ingest_rls_test';
const EXPECTED_ROLE = 'orqentra_ingest';

// ── Fixture — seeded by the harness, as the owner, before this suite connects ─────────────────────
const ORG_A = 'f0e10000-0000-4000-8000-0000000000a1';
const ORG_B = 'f0e20000-0000-4000-8000-0000000000b2';
const A_ODOO = 'f0e1c000-0000-4000-8000-0000000000a1'; // enabled, odoo
const A_BC = 'f0e1c000-0000-4000-8000-0000000000a2'; // enabled, dynamics365_business_central
const A_OFF = 'f0e1c000-0000-4000-8000-0000000000a3'; // DISABLED, odoo
const B_ODOO = 'f0e2c000-0000-4000-8000-0000000000b1'; // enabled, odoo — org B
const MISSING = 'f0e9c000-0000-4000-8000-0000000000ff'; // exists nowhere

function principal(organizationId: string): VerifiedServicePrincipal {
  return Object.freeze({
    organizationId,
    subject: 'orqentra-api-connector-dispatch',
    tokenId: randomUUID(),
    expiresAt: new Date(Date.now() + 300_000),
  });
}

function newPool(max: number, overrides: Record<string, unknown> = {}): Pool {
  return new Pool({
    host: env.host,
    port: Number(env.port),
    database: env.database,
    user: env.user,
    password: env.password,
    max,
    ...overrides,
  });
}

/** Records every client the lookup checks out, so "same physical connection" is observed, not assumed. */
function recording(pool: Pool) {
  const clients: PoolClient[] = [];
  const wrapped: ConnectorBindingPool & { connects: number } = {
    connects: 0,
    async connect() {
      wrapped.connects += 1;
      const client = await pool.connect();
      clients.push(client);
      return client;
    },
  };
  return { wrapped, clients };
}

async function contextVisibleOn(client: PoolClient) {
  const { rows } = await client.query(
    `SELECT current_setting('app.current_organization_id', true) AS ctx,
            current_setting('transaction_read_only') AS ro,
            (SELECT count(*)::int FROM connectors) AS visible`,
  );
  return rows[0] as { ctx: string | null; ro: string; visible: number };
}

const suite = configured ? describe : describe.skip;

suite('S3b connector binding — real PostgreSQL as the orqentra_ingest role', () => {
  let pool: Pool;
  let binder: ConnectorBinder;

  beforeAll(async () => {
    // Refuse anything but the disposable target, before a single assertion runs.
    expect(env.database).toBe(EXPECTED_DATABASE);
    expect(env.user).toBe(EXPECTED_ROLE);
    pool = newPool(4);
    binder = new ConnectorBinder(new PgConnectorBindingLookup(pool));
  });

  afterAll(async () => {
    await pool?.end();
  });

  // ── Identity and posture, answered by PostgreSQL itself ──────────────────────────────────────
  describe('the application connection is a DIRECT LOGIN as a least-privilege role', () => {
    it('session_user = current_user = orqentra_ingest, on the disposable database', async () => {
      const { rows } = await pool.query(
        'SELECT session_user::text AS s, current_user::text AS c, current_database()::text AS d',
      );
      expect(rows[0]).toEqual({ s: EXPECTED_ROLE, c: EXPECTED_ROLE, d: EXPECTED_DATABASE });
    });

    it('is LOGIN, NOSUPERUSER, NOBYPASSRLS, NOINHERIT, NOREPLICATION, NOCREATEDB, NOCREATEROLE', async () => {
      const { rows } = await pool.query(
        `SELECT rolcanlogin, rolsuper, rolbypassrls, rolinherit, rolreplication, rolcreatedb, rolcreaterole
           FROM pg_roles WHERE rolname = current_user`,
      );
      expect(rows).toEqual([{
        rolcanlogin: true, rolsuper: false, rolbypassrls: false, rolinherit: false,
        rolreplication: false, rolcreatedb: false, rolcreaterole: false,
      }]);
    });

    it('holds no role membership and owns nothing in this database', async () => {
      const { rows } = await pool.query(
        `SELECT (SELECT count(*)::int FROM pg_auth_members m JOIN pg_roles r ON r.oid = m.member
                  WHERE r.rolname = current_user) AS memberships,
                (SELECT count(*)::int FROM pg_class c JOIN pg_roles r ON r.oid = c.relowner
                  WHERE r.rolname = current_user) AS owned_relations,
                (SELECT count(*)::int FROM pg_namespace n JOIN pg_roles r ON r.oid = n.nspowner
                  WHERE r.rolname = current_user) AS owned_schemas,
                (SELECT count(*)::int FROM pg_proc p JOIN pg_roles r ON r.oid = p.proowner
                  WHERE r.rolname = current_user) AS owned_functions`,
      );
      expect(rows[0]).toEqual({ memberships: 0, owned_relations: 0, owned_schemas: 0, owned_functions: 0 });
    });

    it('connectors carries RLS ENABLED and FORCED', async () => {
      const { rows } = await pool.query(
        `SELECT relrowsecurity, relforcerowsecurity FROM pg_class WHERE oid = 'public.connectors'::regclass`,
      );
      expect(rows[0]).toEqual({ relrowsecurity: true, relforcerowsecurity: true });
    });
  });

  describe('the S2 grant surface: exactly what S3b needs, and nothing more', () => {
    it('holds CONNECT, USAGE on public and SELECT on connectors', async () => {
      const { rows } = await pool.query(
        `SELECT has_database_privilege(current_database(), 'CONNECT') AS connect,
                has_schema_privilege('public', 'USAGE') AS usage,
                has_schema_privilege('public', 'CREATE') AS create_schema,
                has_table_privilege('public.connectors', 'SELECT') AS select_connectors`,
      );
      expect(rows[0]).toEqual({ connect: true, usage: true, create_schema: false, select_connectors: true });
    });

    it.each(['INSERT', 'UPDATE', 'DELETE', 'TRUNCATE', 'REFERENCES', 'TRIGGER'])(
      'holds no %s on connectors',
      async (verb) => {
        const { rows } = await pool.query(`SELECT has_table_privilege('public.connectors', $1) AS has`, [verb]);
        expect(rows[0].has).toBe(false);
      },
    );

    it('can read no other table in public', async () => {
      const { rows } = await pool.query(
        `SELECT coalesce(string_agg(c.relname, ',' ORDER BY c.relname), '') AS readable
           FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
          WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p') AND c.relname <> 'connectors'
            AND has_table_privilege(c.oid, 'SELECT')`,
      );
      expect(rows[0].readable).toBe('');
    });

    it.each([
      ['UPDATE', `UPDATE connectors SET enabled = false WHERE id = '${A_ODOO}'`],
      ['INSERT', `INSERT INTO connectors (organization_id, connector_type, source_system, credential_ref, transport_mode,
                                       event_type_definitions)
                  VALUES ('${ORG_A}', 'erp', 'odoo', 'vault://x', 'polling',
                          '[{"event_type":"sale_order_created","default_category":"commercial","default_subcategory":"sales","default_severity":"info"}]'::jsonb)`],
      ['DELETE', `DELETE FROM connectors WHERE id = '${A_ODOO}'`],
      ['TRUNCATE', 'TRUNCATE connectors'],
      ['a read of users', 'SELECT 1 FROM users LIMIT 1'],
      ['SET ROLE to the owner', 'SET ROLE orqentra_dev'],
    ])('an executed %s is refused (42501), even inside its own tenant context', async (_label, statement) => {
      const client = await pool.connect();
      try {
        await client.query('BEGIN');
        await client.query("SELECT set_config('app.current_organization_id', $1, true)", [ORG_A]);
        const error = await client.query(statement).catch((e: { code?: string }) => e);
        expect((error as { code?: string }).code).toBe('42501');
      } finally {
        await client.query('ROLLBACK');
        client.release();
      }
    });
  });

  // ── Binding scenarios, through production code ───────────────────────────────────────────────
  describe('binding decisions', () => {
    it('A. own tenant, enabled connector, exact source_system → bound', async () => {
      expect(await binder.bind(principal(ORG_A), { organizationId: ORG_A, connectorId: A_ODOO, sourceSystem: 'odoo' }))
        .toEqual({ ok: true, binding: { organizationId: ORG_A, connectorId: A_ODOO, sourceSystem: 'odoo' } });
      expect(await binder.bind(principal(ORG_B), { organizationId: ORG_B, connectorId: B_ODOO, sourceSystem: 'odoo' }))
        .toEqual({ ok: true, binding: { organizationId: ORG_B, connectorId: B_ODOO, sourceSystem: 'odoo' } });
    });

    it('A. end to end: a signed service token → S3a verifier → S3b binder', async () => {
      const { privateKey, publicKey } = generateKeyPairSync('rsa', { modulusLength: 2048 });
      const token = jwtSign(
        { sub: 'orqentra-api-connector-dispatch', org: ORG_A, token_use: 'service', scope: 'events:publish', jti: randomUUID() },
        privateKey,
        { algorithm: 'RS256', expiresIn: 300, audience: 'orqentra-ingest', issuer: 'orqentra-iam-rls-test' },
      );
      const verified = new ServiceTokenVerifier({
        publicKeyPem: publicKey.export({ type: 'spki', format: 'pem' }).toString(),
        issuer: 'orqentra-iam-rls-test',
      }).verify(token);
      expect(verified.ok).toBe(true);
      if (!verified.ok) return;
      expect(await binder.bind(verified.principal, { organizationId: ORG_A, connectorId: A_BC, sourceSystem: 'dynamics365_business_central' }))
        .toEqual({ ok: true, binding: { organizationId: ORG_A, connectorId: A_BC, sourceSystem: 'dynamics365_business_central' } });
    });

    it('B. body organization ≠ token organization → rejected with ZERO connection checkout', async () => {
      const fresh = newPool(1);
      const { wrapped } = recording(fresh);
      try {
        const result = await new ConnectorBinder(new PgConnectorBindingLookup(wrapped)).bind(
          principal(ORG_A),
          { organizationId: ORG_B, connectorId: B_ODOO, sourceSystem: 'odoo' },
        );
        expect(result).toEqual({ ok: false, rejection: ConnectorBindingRejection.OrganizationMismatch });
        expect(wrapped.connects).toBe(0);
        expect(fresh.totalCount).toBe(0); // the pool never opened a physical connection
      } finally {
        await fresh.end();
      }
    });

    it('C + D. a FOREIGN connector is indistinguishable from a MISSING one', async () => {
      // Non-vacuity: B_ODOO really exists — its own organization binds it.
      expect((await binder.bind(principal(ORG_B), { organizationId: ORG_B, connectorId: B_ODOO, sourceSystem: 'odoo' })).ok).toBe(true);

      const foreign = await binder.bind(principal(ORG_A), { organizationId: ORG_A, connectorId: B_ODOO, sourceSystem: 'odoo' });
      const missing = await binder.bind(principal(ORG_A), { organizationId: ORG_A, connectorId: MISSING, sourceSystem: 'odoo' });

      expect(foreign).toEqual({ ok: false, rejection: ConnectorBindingRejection.ConnectorNotFound });
      expect(missing).toEqual(foreign);
      expect(JSON.stringify(foreign)).toBe(JSON.stringify(missing));
    });

    it('C. the foreign connector is invisible even to the lookup itself', async () => {
      const lookup = new PgConnectorBindingLookup(pool);
      expect(await lookup.findConnector(ORG_A, B_ODOO)).toBeNull();
      expect(await lookup.findConnector(ORG_B, B_ODOO)).toEqual({ enabled: true, sourceSystem: 'odoo' });
    });

    it('E. a disabled connector → rejected', async () => {
      expect(await binder.bind(principal(ORG_A), { organizationId: ORG_A, connectorId: A_OFF, sourceSystem: 'odoo' }))
        .toEqual({ ok: false, rejection: ConnectorBindingRejection.ConnectorDisabled });
    });

    it.each(['dynamics365_business_central', 'Odoo', 'odoo ', 'ODOO'])(
      'F. own, enabled connector but source_system %p → rejected',
      async (sourceSystem) => {
        expect(await binder.bind(principal(ORG_A), { organizationId: ORG_A, connectorId: A_ODOO, sourceSystem }))
          .toEqual({ ok: false, rejection: ConnectorBindingRejection.SourceSystemMismatch });
      },
    );

    it('G. a malformed connector id → rejected with ZERO connection checkout', async () => {
      const fresh = newPool(1);
      const { wrapped } = recording(fresh);
      try {
        const b = new ConnectorBinder(new PgConnectorBindingLookup(wrapped));
        for (const connectorId of [A_ODOO.toUpperCase(), 'not-a-uuid', `${A_ODOO}'`, '']) {
          expect(await b.bind(principal(ORG_A), { organizationId: ORG_A, connectorId, sourceSystem: 'odoo' }))
            .toEqual({ ok: false, rejection: ConnectorBindingRejection.MalformedConnectorId });
        }
        expect(wrapped.connects).toBe(0);
        expect(fresh.totalCount).toBe(0);
      } finally {
        await fresh.end();
      }
    });

    it('N. the ADDRESSED connector is bound, not merely any connector of the tenant', async () => {
      // Both A connectors are enabled; each binds only with its own source_system.
      expect((await binder.bind(principal(ORG_A), { organizationId: ORG_A, connectorId: A_BC, sourceSystem: 'dynamics365_business_central' })).ok).toBe(true);
      expect(await binder.bind(principal(ORG_A), { organizationId: ORG_A, connectorId: A_BC, sourceSystem: 'odoo' }))
        .toEqual({ ok: false, rejection: ConnectorBindingRejection.SourceSystemMismatch });
      expect(await binder.bind(principal(ORG_A), { organizationId: ORG_A, connectorId: A_ODOO, sourceSystem: 'dynamics365_business_central' }))
        .toEqual({ ok: false, rejection: ConnectorBindingRejection.SourceSystemMismatch });
    });

    it('a database that cannot be reached is Unavailable — never a binding', async () => {
      const broken = newPool(1, { password: `${env.password}-wrong`, connectionTimeoutMillis: 5000 });
      try {
        const result: ConnectorBindingResult = await new ConnectorBinder(new PgConnectorBindingLookup(broken)).bind(
          principal(ORG_A),
          { organizationId: ORG_A, connectorId: A_ODOO, sourceSystem: 'odoo' },
        );
        expect(result).toEqual({ ok: false, rejection: ConnectorBindingRejection.Unavailable });
      } finally {
        await broken.end();
      }
    });
  });

  // ── The canonical policy's fail-closed behaviour, for this role ──────────────────────────────
  describe('no tenant context fails closed', () => {
    it('H. with NO context set, the role sees zero connectors — including one it could otherwise read', async () => {
      const { rows } = await pool.query(
        `SELECT (SELECT count(*)::int FROM connectors) AS total,
                (SELECT count(*)::int FROM connectors WHERE id = $1) AS addressed`,
        [A_ODOO],
      );
      expect(rows[0]).toEqual({ total: 0, addressed: 0 });
    });

    it('I. with an EMPTY context, the role sees zero connectors', async () => {
      const client = await pool.connect();
      try {
        await client.query('BEGIN');
        await client.query("SELECT set_config('app.current_organization_id', '', true)");
        const { rows } = await client.query('SELECT count(*)::int AS n FROM connectors');
        expect(rows[0].n).toBe(0);
      } finally {
        await client.query('ROLLBACK');
        client.release();
      }
    });
  });

  // ── Connection reuse: the context must die with its transaction ──────────────────────────────
  describe('pooled connections never carry a tenant context forward', () => {
    let single: Pool;
    let rec: ReturnType<typeof recording>;
    let b: ConnectorBinder;

    beforeEach(() => {
      single = newPool(1);
      rec = recording(single);
      b = new ConnectorBinder(new PgConnectorBindingLookup(rec.wrapped));
    });

    afterEach(async () => {
      await single.end();
    });

    it('J. after a COMMITted binding, the SAME physical connection has no tenant context and sees nothing', async () => {
      expect((await b.bind(principal(ORG_A), { organizationId: ORG_A, connectorId: A_ODOO, sourceSystem: 'odoo' })).ok).toBe(true);

      const again = await single.connect();
      try {
        expect(again).toBe(rec.clients[0]); // the same pg Client object: the same backend
        const state = await contextVisibleOn(again);
        expect(state.ctx ?? '').toBe('');
        expect(state.ro).toBe('off'); // not still inside the READ ONLY transaction
        expect(state.visible).toBe(0);
      } finally {
        again.release();
      }
    });

    it('K. after a failure mid-transaction, ROLLBACK clears the context on the SAME connection', async () => {
      // Fault injected AFTER BEGIN and the tenant context have really reached the server, and
      // before the SELECT is sent. Everything else is production code on a real connection.
      const failing: ConnectorBindingPool = {
        async connect() {
          const real = await rec.wrapped.connect();
          return new Proxy(real, {
            get(target, prop, receiver) {
              if (prop === 'query') {
                return (text: string, values?: unknown[]) =>
                  text === CONNECTOR_BINDING_SQL.selectConnector
                    ? Promise.reject(new Error('injected fault'))
                    : target.query(text, values);
              }
              const value = Reflect.get(target, prop, receiver);
              return typeof value === 'function' ? value.bind(target) : value;
            },
          });
        },
      };
      const result = await new ConnectorBinder(new PgConnectorBindingLookup(failing)).bind(
        principal(ORG_A),
        { organizationId: ORG_A, connectorId: A_ODOO, sourceSystem: 'odoo' },
      );
      expect(result).toEqual({ ok: false, rejection: ConnectorBindingRejection.Unavailable });

      const again = await single.connect();
      try {
        expect(again).toBe(rec.clients[0]); // returned to the pool, not destroyed: ROLLBACK succeeded
        const state = await contextVisibleOn(again);
        expect(state.ctx ?? '').toBe('');
        expect(state.ro).toBe('off');
        expect(state.visible).toBe(0);
      } finally {
        again.release();
      }
    });

    it('L. A → B on ONE pooled connection: B sees only B, and A’s context never leaks', async () => {
      const pidOf = async () => {
        const c = await single.connect();
        try { return (await c.query('SELECT pg_backend_pid() AS pid')).rows[0].pid as number; }
        finally { c.release(); }
      };
      const pid = await pidOf();

      expect((await b.bind(principal(ORG_A), { organizationId: ORG_A, connectorId: A_ODOO, sourceSystem: 'odoo' })).ok).toBe(true);
      // Immediately after A, on the same backend, B's view:
      expect(await b.bind(principal(ORG_B), { organizationId: ORG_B, connectorId: A_ODOO, sourceSystem: 'odoo' }))
        .toEqual({ ok: false, rejection: ConnectorBindingRejection.ConnectorNotFound });
      expect((await b.bind(principal(ORG_B), { organizationId: ORG_B, connectorId: B_ODOO, sourceSystem: 'odoo' })).ok).toBe(true);
      // And back: A still cannot see B's.
      expect(await b.bind(principal(ORG_A), { organizationId: ORG_A, connectorId: B_ODOO, sourceSystem: 'odoo' }))
        .toEqual({ ok: false, rejection: ConnectorBindingRejection.ConnectorNotFound });

      expect(new Set(rec.clients).size).toBe(1);
      expect(await pidOf()).toBe(pid);
    });

    it('M. the tenant setting never becomes a SESSION setting', async () => {
      await b.bind(principal(ORG_A), { organizationId: ORG_A, connectorId: A_ODOO, sourceSystem: 'odoo' });
      const again = await single.connect();
      try {
        // A session-level value would survive COMMIT and show here, in a brand-new transaction.
        await again.query('BEGIN');
        const { rows } = await again.query(
          `SELECT current_setting('app.current_organization_id', true) AS ctx,
                  (SELECT count(*)::int FROM connectors) AS visible`,
        );
        await again.query('COMMIT');
        expect(rows[0].ctx ?? '').toBe('');
        expect(rows[0].visible).toBe(0);
      } finally {
        again.release();
      }
    });
  });
});

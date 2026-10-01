import { Pool, PoolClient } from 'pg';
import { CONTRACT_NOT_FOUND, ConnectorContractLookupResult } from './connector-event-contract';
import {
  CONNECTOR_CONTRACT_SQL,
  ConnectorContractLookupFailed,
  ConnectorContractPool,
  PgConnectorContractLookup,
} from './pg-connector-contract-lookup';
import { decideEventTypeContract } from './event-type-contract-decision';
import { readSourceEventTypeCarrier } from './source-event-type-carrier';

/**
 * E2 — REAL PostgreSQL, REAL RLS, the REAL orqentra_validate role, through the PRODUCTION PgConnectorContractLookup.
 *
 * Runs only under scripts/test-validate-contract-lookup-harness.ps1, which starts a THROWAWAY PostgreSQL cluster,
 * applies the Flyway chain V001 → V041, creates the literal `orqentra_validate` role out-of-band with the E1 posture,
 * applies the committed E1 grant script UNMODIFIED, seeds the two-tenant fixture below, and hands this suite a DIRECT
 * LOGIN as that role. No SET ROLE, no owner connection, no BYPASSRLS anywhere in this file. Without the harness the
 * suite is skipped — it never falls back to any other database, and it never touches real development.
 *
 * Raw SQL appears only where the question is about PostgreSQL itself (identity, privileges, what a reused physical
 * connection can still see).
 */

const env = {
  host: process.env.VALIDATE_CONTRACT_LOOKUP_HOST,
  port: process.env.VALIDATE_CONTRACT_LOOKUP_PORT,
  database: process.env.VALIDATE_CONTRACT_LOOKUP_DATABASE,
  user: process.env.VALIDATE_CONTRACT_LOOKUP_USER,
  password: process.env.VALIDATE_CONTRACT_LOOKUP_PASSWORD,
};
const configured = Object.values(env).every((v) => typeof v === 'string' && v.length > 0);

const EXPECTED_DATABASE = 'orqentra_validate_lookup_test';
const EXPECTED_ROLE = 'orqentra_validate';

// ── Fixture — seeded by the harness, as the owner, before this suite connects ────────────────────────────────────
const ORG_A = 'f0e10000-0000-4000-8000-0000000000a1';
const ORG_B = 'f0e20000-0000-4000-8000-0000000000b2';
const A_ODOO = 'f0e1c000-0000-4000-8000-0000000000a1'; // odoo: sale_order_created
const A_BC = 'f0e1c000-0000-4000-8000-0000000000a2'; // business central: two types; DISABLED
const A_DUP = 'f0e1c000-0000-4000-8000-0000000000a3'; // odoo: sale_order_created twice + invoice_paid
const B_ODOO = 'f0e2c000-0000-4000-8000-0000000000b1'; // odoo — org B
const MISSING = 'f0e9c000-0000-4000-8000-0000000000ff'; // exists nowhere
const BC = 'dynamics365_business_central';

function newPool(max: number, overrides: Record<string, unknown> = {}): Pool {
  const pool = new Pool({
    host: env.host,
    port: Number(env.port),
    database: env.database,
    user: env.user,
    password: env.password,
    max,
    connectionTimeoutMillis: 3000,
    ...overrides,
  });
  pool.on('error', () => undefined);
  return pool;
}

/** Records every client the lookup checks out, so "same physical connection" is observed, not assumed. */
function recording(pool: Pool) {
  const clients: PoolClient[] = [];
  const wrapped: ConnectorContractPool & { connects: number } = {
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

/**
 * A pool whose clients rewrite ONE statement before it reaches PostgreSQL — used only to provoke real server errors
 * (permission denied, timeout, malformed context) inside the production lookup's own transaction discipline.
 */
function rewriting(pool: Pool, rewrite: (text: string, values?: unknown[]) => { text: string; values?: unknown[] }) {
  return {
    async connect() {
      const client = await pool.connect();
      return new Proxy(client, {
        get(target, prop, receiver) {
          if (prop === 'query') {
            return (text: string, values?: unknown[]) => {
              const next = rewrite(text, values);
              return target.query(next.text, next.values);
            };
          }
          const value = Reflect.get(target, prop, receiver);
          return typeof value === 'function' ? value.bind(target) : value;
        },
      }) as PoolClient;
    },
  } satisfies ConnectorContractPool;
}

async function contextOn(client: PoolClient) {
  const { rows } = await client.query(
    `SELECT pg_backend_pid() AS pid,
            coalesce(nullif(current_setting('app.current_organization_id', true), ''), '<unset>') AS ctx,
            (SELECT count(id)::int FROM connectors) AS visible`,
  );
  return rows[0] as { pid: number; ctx: string; visible: number };
}

const declared = (result: ConnectorContractLookupResult) =>
  result.kind === 'Found' ? [...result.contract.declaredEventTypes].sort() : null;

const suite = configured ? describe : describe.skip;

suite('E2 connector contract lookup — real PostgreSQL as the orqentra_validate role', () => {
  let pool: Pool;
  let lookup: PgConnectorContractLookup;

  beforeAll(() => {
    // Refuse anything but the disposable target, before a single assertion runs.
    expect(env.database).toBe(EXPECTED_DATABASE);
    expect(env.user).toBe(EXPECTED_ROLE);
    expect(env.host).toBe('127.0.0.1');
    pool = newPool(4);
    lookup = new PgConnectorContractLookup(pool);
  });

  afterAll(async () => {
    await pool?.end();
  });

  // ── 0. Who is connected ───────────────────────────────────────────────────────────────────────────────────────
  describe('a DIRECT LOGIN as the least-privilege E1 role', () => {
    it('session_user = current_user = orqentra_validate, on the disposable database', async () => {
      const { rows } = await pool.query(
        'SELECT session_user::text AS s, current_user::text AS c, current_database()::text AS d',
      );
      expect(rows[0]).toEqual({ s: EXPECTED_ROLE, c: EXPECTED_ROLE, d: EXPECTED_DATABASE });
    });

    it('is LOGIN, NOSUPERUSER, NOBYPASSRLS, NOINHERIT, NOREPLICATION, NOCREATEDB, NOCREATEROLE, no memberships', async () => {
      const { rows } = await pool.query(
        `SELECT rolcanlogin, rolsuper, rolbypassrls, rolinherit, rolreplication, rolcreatedb, rolcreaterole,
                (SELECT count(*)::int FROM pg_auth_members m WHERE m.member = r.oid) AS memberships
           FROM pg_roles r WHERE rolname = current_user`,
      );
      expect(rows).toEqual([{
        rolcanlogin: true, rolsuper: false, rolbypassrls: false, rolinherit: false,
        rolreplication: false, rolcreatedb: false, rolcreaterole: false, memberships: 0,
      }]);
    });

    it('connectors carries RLS ENABLED and FORCED', async () => {
      const { rows } = await pool.query(
        `SELECT relrowsecurity, relforcerowsecurity FROM pg_class WHERE oid = 'public.connectors'::regclass`,
      );
      expect(rows[0]).toEqual({ relrowsecurity: true, relforcerowsecurity: true });
    });

    it('holds exactly the E1 column grant: four connectors columns, SELECT only, no table-level SELECT', async () => {
      const { rows } = await pool.query(
        `SELECT string_agg(a.attname, ',' ORDER BY a.attname) AS readable,
                has_table_privilege('public.connectors', 'SELECT') AS table_select
           FROM pg_attribute a
          WHERE a.attrelid = 'public.connectors'::regclass AND a.attnum > 0 AND NOT a.attisdropped
            AND has_column_privilege('public.connectors', a.attname, 'SELECT')`,
      );
      expect(rows[0]).toEqual({
        readable: 'event_type_definitions,id,organization_id,source_system',
        table_select: false,
      });
    });
  });

  // ── 1–3. Own tenant ───────────────────────────────────────────────────────────────────────────────────────────
  describe('own tenant: the production lookup reads the contract', () => {
    it('org A / its odoo connector → Found, source system odoo, declared membership parsed', async () => {
      const result = await lookup.lookup(ORG_A, A_ODOO);
      expect(result.kind).toBe('Found');
      expect(result.kind === 'Found' && result.contract.sourceSystem).toBe('odoo');
      expect(declared(result)).toEqual(['sale_order_created']);
    });

    it('org A / its Business Central connector → Found with BOTH declared types (enabled is not the contract)', async () => {
      const result = await lookup.lookup(ORG_A, A_BC);
      expect(result.kind === 'Found' && result.contract.sourceSystem).toBe(BC);
      expect(declared(result)).toEqual(['inventory_ledger_entry_upserted', 'sales_order_upserted']);
    });

    it('duplicate stored entries collapse into one member', async () => {
      const result = await lookup.lookup(ORG_A, A_DUP);
      expect(declared(result)).toEqual(['invoice_paid', 'sale_order_created']);
    });

    it('org B / its connector → Found', async () => {
      const result = await lookup.lookup(ORG_B, B_ODOO);
      expect(result.kind === 'Found' && result.contract.sourceSystem).toBe('odoo');
    });

    it('the result is exactly the narrow contract: nothing but the source system and the declared set', async () => {
      const result = await lookup.lookup(ORG_A, A_ODOO);
      expect(Object.keys(result).sort()).toEqual(['contract', 'kind']);
      expect(result.kind === 'Found' && Object.keys(result.contract).sort()).toEqual(['declaredEventTypes', 'sourceSystem']);
      expect(JSON.stringify(result)).not.toMatch(/vault:|credential|_harness/);
    });

    it('end to end with the pure core: declared → allowed; undeclared, case-variant and source_raw-only → refused', async () => {
      const contract = await lookup.lookup(ORG_A, A_ODOO);
      const decide = (payload: unknown, sourceRaw = 'sale.order,1', source = 'odoo') =>
        decideEventTypeContract({
          eventSourceSystem: source,
          carrier: readSourceEventTypeCarrier({ source_system: source, source_raw: sourceRaw, payload }),
          contract,
        });
      expect(decide({ _source_event_type: 'sale_order_created' })).toEqual({ outcome: 'allowed' });
      expect(decide({ _source_event_type: 'invoice_paid' })).toMatchObject({ detail: 'event_type_contract', cause: 'event_type_undeclared' });
      expect(decide({ _source_event_type: 'SALE_ORDER_CREATED' })).toMatchObject({ detail: 'event_type_contract' });
      expect(decide({}, 'sale_order_created')).toMatchObject({ detail: 'event_type_contract', cause: 'carrier_missing' });
      expect(decide({ _source_event_type: 'sale_order_created' }, 'x', BC)).toMatchObject({ detail: 'body.source_system' });
    });
  });

  // ── 4. Foreign tenant ≡ missing ───────────────────────────────────────────────────────────────────────────────
  describe('a foreign tenant is indistinguishable from a missing connector', () => {
    it('org A asking for the org-B connector → the one NotFound value', async () => {
      expect(await lookup.lookup(ORG_A, B_ODOO)).toBe(CONTRACT_NOT_FOUND);
    });

    it('org B asking for the org-A connector → the one NotFound value', async () => {
      expect(await lookup.lookup(ORG_B, A_ODOO)).toBe(CONTRACT_NOT_FOUND);
    });

    it('a connector that exists nowhere → the SAME value, through the SAME statements, also COMMITted', async () => {
      const sent = (rec: { texts: string[] }) => rewriting(pool, (text, values) => (rec.texts.push(text), { text, values }));
      const foreign = { texts: [] as string[] };
      const missing = { texts: [] as string[] };
      const a = await new PgConnectorContractLookup(sent(foreign)).lookup(ORG_A, B_ODOO);
      const b = await new PgConnectorContractLookup(sent(missing)).lookup(ORG_A, MISSING);
      expect(a).toBe(CONTRACT_NOT_FOUND);
      expect(b).toBe(a);
      expect(JSON.stringify(a)).toBe(JSON.stringify(b));
      expect(foreign.texts).toEqual(missing.texts);
      expect(foreign.texts).toEqual([
        CONNECTOR_CONTRACT_SQL.begin, CONNECTOR_CONTRACT_SQL.setTenant, CONNECTOR_CONTRACT_SQL.selectContract,
        CONNECTOR_CONTRACT_SQL.commit,
      ]);
    });

    it('RLS alone (no predicate) under org A context lists exactly the org-A connectors', async () => {
      const client = await pool.connect();
      try {
        await client.query('BEGIN READ ONLY');
        await client.query("SELECT set_config('app.current_organization_id', $1, true)", [ORG_A]);
        const { rows } = await client.query('SELECT id FROM connectors ORDER BY id');
        await client.query('COMMIT');
        expect(rows.map((r) => r.id)).toEqual([A_ODOO, A_BC, A_DUP]);
      } finally {
        client.release();
      }
    });
  });

  // ── 5. No tenant context ──────────────────────────────────────────────────────────────────────────────────────
  describe('no tenant context: zero rows, safely', () => {
    it('the contract SELECT itself, without set_config, returns zero rows even for an own-tenant key', async () => {
      const { rows } = await pool.query(CONNECTOR_CONTRACT_SQL.selectContract, [A_ODOO, ORG_A]);
      expect(rows).toEqual([]);
    });

    it('a lookup whose tenant context is dropped answers NotFound — never a foreign or permissive contract', async () => {
      const noContext = rewriting(pool, (text, values) =>
        text === CONNECTOR_CONTRACT_SQL.setTenant ? { text: 'SELECT 1' } : { text, values },
      );
      expect(await new PgConnectorContractLookup(noContext).lookup(ORG_A, A_ODOO)).toBe(CONTRACT_NOT_FOUND);
    });
  });

  // ── 6. Transaction-local context ──────────────────────────────────────────────────────────────────────────────
  describe('the tenant context is transaction-local: nothing leaks to the next borrower', () => {
    it.each([
      ['a Found lookup', ORG_A, A_ODOO],
      ['a NotFound lookup', ORG_A, B_ODOO],
    ])('after %s, the SAME physical connection has no context and sees zero rows', async (_label, org, conn) => {
      const single = newPool(1);
      try {
        const { wrapped, clients } = recording(single);
        await new PgConnectorContractLookup(wrapped).lookup(org, conn);
        expect(wrapped.connects).toBe(1);

        const next = await single.connect();
        try {
          expect(next).toBe(clients[0]); // max 1: the very connection the lookup used
          const after = await contextOn(next);
          expect(after.ctx).toBe('<unset>');
          expect(after.visible).toBe(0);
        } finally {
          next.release();
        }
      } finally {
        await single.end();
      }
    });

    it('inside the lookup the transaction is READ ONLY and the context is the verified organization', async () => {
      const seen: Array<{ ro: string; ctx: string }> = [];
      const probing = {
        async connect() {
          const client = await pool.connect();
          const query = client.query.bind(client) as (text: string, values?: unknown[]) => Promise<{ rows: unknown[] }>;
          return new Proxy(client, {
            get(target, prop, receiver) {
              if (prop === 'query') {
                return async (text: string, values?: unknown[]) => {
                  if (text === CONNECTOR_CONTRACT_SQL.selectContract) {
                    const { rows } = await query(
                      "SELECT current_setting('transaction_read_only') AS ro, current_setting('app.current_organization_id', true) AS ctx",
                    );
                    seen.push(rows[0] as { ro: string; ctx: string });
                  }
                  return query(text, values);
                };
              }
              const value = Reflect.get(target, prop, receiver);
              return typeof value === 'function' ? value.bind(target) : value;
            },
          }) as PoolClient;
        },
      } satisfies ConnectorContractPool;
      expect((await new PgConnectorContractLookup(probing).lookup(ORG_A, A_ODOO)).kind).toBe('Found');
      expect(seen).toEqual([{ ro: 'on', ctx: ORG_A }]);
    });

    it('CONTROL: a SESSION-level context DOES outlive its transaction (so the check above can fail)', async () => {
      const single = newPool(1);
      try {
        const client = await single.connect();
        try {
          await client.query('BEGIN READ ONLY');
          await client.query("SELECT set_config('app.current_organization_id', $1, false)", [ORG_A]);
          await client.query('COMMIT');
          const after = await contextOn(client);
          expect(after.ctx).toBe(ORG_A);
          expect(after.visible).toBe(3);
        } finally {
          client.release(true); // destroyed: this connection now carries a session context
        }
      } finally {
        await single.end();
      }
    });
  });

  // ── 7–9. Column, star and write denials ───────────────────────────────────────────────────────────────────────
  describe('the role cannot read beyond the contract or write anything', () => {
    async function asTenantA(statement: string) {
      const client = await pool.connect();
      try {
        await client.query('BEGIN');
        await client.query("SELECT set_config('app.current_organization_id', $1, true)", [ORG_A]);
        try {
          await client.query(statement);
          return { code: 'none' };
        } catch (e) {
          return { code: (e as { code?: string }).code };
        } finally {
          await client.query('ROLLBACK');
        }
      } finally {
        client.release();
      }
    }

    it.each(['credential_ref', 'configuration', 'ues_mapping', 'enabled', 'connector_type', 'transport_mode'])(
      'SELECT %s is refused (42501), even in its own tenant context',
      async (column) => {
        expect(await asTenantA(`SELECT ${column} FROM connectors WHERE id = '${A_ODOO}'`)).toEqual({ code: '42501' });
      },
    );

    it('SELECT * is refused (42501)', async () => {
      expect(await asTenantA('SELECT * FROM connectors')).toEqual({ code: '42501' });
    });

    it('a whole-row reference is refused (42501)', async () => {
      expect(await asTenantA('SELECT c::text FROM connectors c')).toEqual({ code: '42501' });
    });

    it.each([
      ['INSERT', `INSERT INTO connectors (organization_id, connector_type, source_system, credential_ref, transport_mode)
                  VALUES ('${ORG_A}', 'erp', 'odoo', 'vault://x', 'polling')`],
      ['UPDATE', `UPDATE connectors SET source_system = 'x' WHERE id = '${A_ODOO}'`],
      ['UPDATE of a contract column', `UPDATE connectors SET event_type_definitions = event_type_definitions WHERE id = '${A_ODOO}'`],
      ['DELETE', `DELETE FROM connectors WHERE id = '${A_ODOO}'`],
      ['TRUNCATE', 'TRUNCATE connectors'],
      ['a read of another table', 'SELECT 1 FROM organizations LIMIT 1'],
    ])('%s is refused (42501)', async (_label, statement) => {
      expect(await asTenantA(statement)).toEqual({ code: '42501' });
    });

    it('the fixture is unchanged after every refused write', async () => {
      expect(declared(await lookup.lookup(ORG_A, A_ODOO))).toEqual(['sale_order_created']);
    });
  });

  // ── 10. Database failures stay failures ───────────────────────────────────────────────────────────────────────
  describe('database / permission errors THROW — they never become NotFound, Unusable or a refusal', () => {
    async function failureOf(target: ConnectorContractPool) {
      const outcome = await new PgConnectorContractLookup(target).lookup(ORG_A, A_ODOO).then(
        (result) => ({ resolved: result }),
        (error: unknown) => ({ error }),
      );
      expect(outcome).not.toHaveProperty('resolved');
      const error = (outcome as { error: unknown }).error;
      expect(error).toBeInstanceOf(ConnectorContractLookupFailed);
      expect((error as Error).message).toBe('Connector contract lookup failed.');
      // Feeding the failure to the decision core is rejected, not decided.
      expect(() =>
        decideEventTypeContract({
          eventSourceSystem: 'odoo',
          carrier: { status: 'present', eventType: 'sale_order_created' },
          contract: error as never,
        }),
      ).toThrow();
      return error as ConnectorContractLookupFailed;
    }

    it('permission denied (a forbidden column slipped into the SELECT) → throws, rolled back', async () => {
      const widened = rewriting(pool, (text, values) =>
        text === CONNECTOR_CONTRACT_SQL.selectContract
          ? { text: text.replace('SELECT source_system,', 'SELECT source_system, credential_ref,'), values }
          : { text, values },
      );
      expect((await failureOf(widened)).failure).toBe('statement');
    });

    it('permission denied (SELECT *) → throws', async () => {
      const star = rewriting(pool, (text, values) =>
        text === CONNECTOR_CONTRACT_SQL.selectContract
          ? { text: 'SELECT * FROM connectors WHERE id = $1 AND organization_id = $2', values }
          : { text, values },
      );
      expect((await failureOf(star)).failure).toBe('statement');
    });

    it('a statement timeout (57014) → throws', async () => {
      const slow = newPool(1, { statement_timeout: 50 });
      try {
        const sleepy = rewriting(slow, (text, values) =>
          text === CONNECTOR_CONTRACT_SQL.selectContract
            ? { text: `${text} AND (SELECT true FROM pg_sleep(1))`, values }
            : { text, values },
        );
        expect((await failureOf(sleepy)).failure).toBe('statement');
      } finally {
        await slow.end();
      }
    });

    it('a malformed tenant context (22P02 in the RLS policy cast) → throws', async () => {
      const badContext = rewriting(pool, (text, values) =>
        text === CONNECTOR_CONTRACT_SQL.setTenant ? { text, values: ['not-a-uuid'] } : { text, values },
      );
      expect((await failureOf(badContext)).failure).toBe('statement');
    });

    it('a wrong password (a real SCRAM login, not trust) → throws a fixed connect failure', async () => {
      const wrong = newPool(1, { password: `wrong-${Date.now()}` });
      try {
        expect((await failureOf(wrong)).failure).toBe('connect');
      } finally {
        await wrong.end();
      }
    });

    it('an unreachable server → throws a fixed connect failure', async () => {
      const nowhere = newPool(1, { port: 1, connectionTimeoutMillis: 1000 });
      try {
        expect((await failureOf(nowhere)).failure).toBe('connect');
      } finally {
        await nowhere.end();
      }
    });

    it('after every failure, the pool still answers correctly and carries no leaked context', async () => {
      expect(declared(await lookup.lookup(ORG_A, A_ODOO))).toEqual(['sale_order_created']);
      const clients = await Promise.all([pool.connect(), pool.connect(), pool.connect(), pool.connect()]);
      try {
        for (const client of clients) expect(await contextOn(client)).toMatchObject({ ctx: '<unset>', visible: 0 });
      } finally {
        clients.forEach((c) => c.release());
      }
    });
  });
});

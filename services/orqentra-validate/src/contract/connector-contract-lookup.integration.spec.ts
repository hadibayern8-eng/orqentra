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
 * E2 / H1c-F5 — REAL PostgreSQL, REAL RLS, the REAL orqentra_validate role, through the PRODUCTION
 * generation-bound PgConnectorContractLookup.
 *
 * Runs only under scripts/test-validate-contract-lookup-harness.ps1, which starts a THROWAWAY PostgreSQL cluster,
 * creates the F2a fence owner, applies the Flyway chain V001 → V042, creates the literal `orqentra_validate` role
 * out-of-band, applies the committed F5 grant script UNMODIFIED, seeds the two-tenant fixture below at generation 1,
 * and hands this suite a DIRECT LOGIN as that role — plus the disposable OWNER, used ONLY to move declarations through
 * V042's own triggers (narrow → new generation, widen → same generation, unusable → new generation). No SET ROLE and no
 * BYPASSRLS on the role's side. Without the harness the suite is skipped — it never touches real development.
 */

const env = {
  host: process.env.VALIDATE_CONTRACT_LOOKUP_HOST,
  port: process.env.VALIDATE_CONTRACT_LOOKUP_PORT,
  database: process.env.VALIDATE_CONTRACT_LOOKUP_DATABASE,
  user: process.env.VALIDATE_CONTRACT_LOOKUP_USER,
  password: process.env.VALIDATE_CONTRACT_LOOKUP_PASSWORD,
  ownerPassword: process.env.VALIDATE_CONTRACT_LOOKUP_OWNER_PASSWORD,
};
const configured = Object.values(env).every((v) => typeof v === 'string' && v.length > 0);

const EXPECTED_DATABASE = 'orqentra_validate_lookup_test';
const EXPECTED_ROLE = 'orqentra_validate';
const OWNER = 'orqentra_dev';

// ── Fixture — seeded by the harness at generation 1, then moved by the owner in beforeAll ───────────────────────────
const ORG_A = 'f0e10000-0000-4000-8000-0000000000a1';
const ORG_B = 'f0e20000-0000-4000-8000-0000000000b2';
const A_ODOO = 'f0e1c000-0000-4000-8000-0000000000a1'; // G1 {sale_order_created} → NARROWED+changed → G2 {invoice_paid}
const A_BC = 'f0e1c000-0000-4000-8000-0000000000a2'; // G1 two BC types → made UNUSABLE ([]) → G2 unusable; DISABLED
const A_DUP = 'f0e1c000-0000-4000-8000-0000000000a3'; // G1 {sale_order_created ×2, invoice_paid} → WIDENED in place
const B_ODOO = 'f0e2c000-0000-4000-8000-0000000000b1'; // odoo — org B, G1 only
const MISSING = 'f0e9c000-0000-4000-8000-0000000000ff'; // exists nowhere
const BC = 'dynamics365_business_central';
const BIGINT_MAX = '9223372036854775807';

const entry = (eventType: string) => ({
  event_type: eventType,
  default_category: 'commercial',
  default_subcategory: 'sales',
  default_severity: 'info',
});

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
 * A pool whose clients rewrite ONE statement before it reaches PostgreSQL — used to provoke real server errors
 * (permission denied, timeout, malformed context) inside the production lookup's own transaction discipline, and to
 * record what was sent.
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
            (SELECT count(id)::int FROM connectors) AS visible,
            (SELECT count(fence_generation)::int FROM connector_event_type_declaration_generations) AS history`,
  );
  return rows[0] as { pid: number; ctx: string; visible: number; history: number };
}

const declared = (result: ConnectorContractLookupResult) =>
  result.kind === 'Found' ? [...result.contract.declaredEventTypes].sort() : null;

const decide = (contract: ConnectorContractLookupResult, eventType: string, source = 'odoo') =>
  decideEventTypeContract({
    eventSourceSystem: source,
    carrier: readSourceEventTypeCarrier({ source_system: source, source_raw: 'sale.order,1', payload: { _source_event_type: eventType } }),
    contract,
  });

const suite = configured ? describe : describe.skip;

suite('E2 / H1c-F5 generation-bound contract lookup — real PostgreSQL as the orqentra_validate role', () => {
  let pool: Pool;
  let owner: Pool;
  let lookup: PgConnectorContractLookup;

  /** Owner write of a declaration — V042's triggers decide the generation and write the history. */
  async function declare(connectorId: string, declaration: unknown) {
    await owner.query('UPDATE connectors SET event_type_definitions = $2::jsonb WHERE id = $1', [
      connectorId,
      JSON.stringify(declaration),
    ]);
  }
  async function generationOf(connectorId: string): Promise<string> {
    const { rows } = await owner.query('SELECT event_type_fence_generation::text AS g FROM connectors WHERE id = $1', [connectorId]);
    return rows[0].g;
  }

  beforeAll(async () => {
    // Refuse anything but the disposable target, before a single assertion runs.
    expect(env.database).toBe(EXPECTED_DATABASE);
    expect(env.user).toBe(EXPECTED_ROLE);
    expect(env.host).toBe('127.0.0.1');
    pool = newPool(4);
    owner = newPool(1, { user: OWNER, password: env.ownerPassword });
    lookup = new PgConnectorContractLookup(pool);

    for (const c of [A_ODOO, A_BC, A_DUP, B_ODOO]) expect(await generationOf(c)).toBe('1');
    await declare(A_ODOO, [entry('invoice_paid')]); // removes sale_order_created → G2
    await declare(A_BC, []); // unusable → G2
    await declare(A_DUP, [entry('sale_order_created'), entry('sale_order_created'), entry('invoice_paid'), entry('sale_order_cancelled')]); // widen → stays G1
    expect(await generationOf(A_ODOO)).toBe('2');
    expect(await generationOf(A_BC)).toBe('2');
    expect(await generationOf(A_DUP)).toBe('1');
  });

  afterAll(async () => {
    await pool?.end();
    await owner?.end();
  });

  // ── 0. Who is connected, and with what authority ──────────────────────────────────────────────────────────────
  describe('a DIRECT LOGIN as the least-privilege F5 role', () => {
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

    it('connectors AND the declaration history carry RLS ENABLED and FORCED', async () => {
      const { rows } = await pool.query(
        `SELECT relname, relrowsecurity, relforcerowsecurity FROM pg_class
          WHERE oid IN ('public.connectors'::regclass, 'public.connector_event_type_declaration_generations'::regclass)
          ORDER BY relname`,
      );
      expect(rows).toEqual([
        { relname: 'connector_event_type_declaration_generations', relrowsecurity: true, relforcerowsecurity: true },
        { relname: 'connectors', relrowsecurity: true, relforcerowsecurity: true },
      ]);
    });

    it('holds exactly the F5 column grants: 3 connectors columns + 4 history columns, SELECT only, no table-level SELECT', async () => {
      const { rows } = await pool.query(
        `SELECT c.relname,
                string_agg(a.attname, ',' ORDER BY a.attname) AS readable,
                has_table_privilege(c.oid, 'SELECT') AS table_select
           FROM pg_class c JOIN pg_attribute a ON a.attrelid = c.oid
          WHERE c.oid IN ('public.connectors'::regclass, 'public.connector_event_type_declaration_generations'::regclass)
            AND a.attnum > 0 AND NOT a.attisdropped AND has_column_privilege(c.oid, a.attnum, 'SELECT')
          GROUP BY c.relname, c.oid ORDER BY c.relname`,
      );
      expect(rows).toEqual([
        {
          relname: 'connector_event_type_declaration_generations',
          readable: 'connector_id,event_type_definitions,fence_generation,organization_id',
          table_select: false,
        },
        { relname: 'connectors', readable: 'id,organization_id,source_system', table_select: false },
      ]);
    });
  });

  // ── 1. Current, superseded, widened, unknown ──────────────────────────────────────────────────────────────────
  describe('the event generation decides WHICH declaration — never the connector current one', () => {
    it('current generation: org B / G1 → Found {sale_order_created}', async () => {
      const result = await lookup.lookup(ORG_B, B_ODOO, '1');
      expect(result.kind === 'Found' && result.contract.sourceSystem).toBe('odoo');
      expect(declared(result)).toEqual(['sale_order_created']);
      expect(decide(result, 'sale_order_created')).toEqual({ outcome: 'allowed' });
    });

    it('SUPERSEDED generation: connector now G2 {invoice_paid}; an event of G1 is judged under G1 {sale_order_created}', async () => {
      const g1 = await lookup.lookup(ORG_A, A_ODOO, '1');
      expect(declared(g1)).toEqual(['sale_order_created']);
      expect(decide(g1, 'sale_order_created')).toEqual({ outcome: 'allowed' });
      const { rows } = await owner.query(
        'SELECT superseded_at IS NOT NULL AS superseded FROM connector_event_type_declaration_generations WHERE connector_id = $1 AND fence_generation = 1',
        [A_ODOO],
      );
      expect(rows).toEqual([{ superseded: true }]);
    });

    it('a type the CURRENT generation declares never rescues an event of an older generation that did not declare it', async () => {
      const g1 = await lookup.lookup(ORG_A, A_ODOO, '1');
      expect(decide(g1, 'invoice_paid')).toMatchObject({ outcome: 'refused', detail: 'event_type_contract', cause: 'event_type_undeclared' });
      const g2 = await lookup.lookup(ORG_A, A_ODOO, '2');
      expect(declared(g2)).toEqual(['invoice_paid']);
      expect(decide(g2, 'invoice_paid')).toEqual({ outcome: 'allowed' });
      expect(decide(g2, 'sale_order_created')).toMatchObject({ cause: 'event_type_undeclared' });
    });

    it('a current generation WIDENED in place answers its widened declaration (duplicates collapse)', async () => {
      const result = await lookup.lookup(ORG_A, A_DUP, '1');
      expect(declared(result)).toEqual(['invoice_paid', 'sale_order_cancelled', 'sale_order_created']);
    });

    it.each(['3', '42', BIGINT_MAX])('a generation with no history row (%s) → GenerationUnknown, no number, no declaration', async (generation) => {
      const result = await lookup.lookup(ORG_A, A_ODOO, generation);
      expect(result).toEqual({ kind: 'GenerationUnknown', sourceSystem: 'odoo' });
      expect(JSON.stringify(result)).not.toContain(generation);
      expect(decide(result, 'sale_order_created')).toEqual({
        outcome: 'refused', code: 'CONNECTOR_UNKNOWN_EVENT_TYPE', detail: 'connector_contract', cause: 'fence_generation_unknown',
      });
    });

    it('an unusable history row (G2 = []) → Unusable; the usable G1 of the same connector still answers', async () => {
      expect(await lookup.lookup(ORG_A, A_BC, '2')).toEqual({ kind: 'Unusable', sourceSystem: BC, defect: 'empty' });
      expect(declared(await lookup.lookup(ORG_A, A_BC, '1'))).toEqual(['inventory_ledger_entry_upserted', 'sales_order_upserted']);
      expect(decide(await lookup.lookup(ORG_A, A_BC, '2'), 'sales_order_upserted', BC)).toMatchObject({ cause: 'declaration_unusable' });
    });

    it('source mismatch is decided against the CONNECTOR source system, before the generation facts', async () => {
      expect(decide(await lookup.lookup(ORG_A, A_ODOO, '1'), 'sale_order_created', BC)).toMatchObject({ cause: 'source_system_mismatch' });
      expect(decide(await lookup.lookup(ORG_A, A_ODOO, '99'), 'sale_order_created', BC)).toMatchObject({ cause: 'source_system_mismatch' });
    });

    it('the result is exactly the narrow contract: nothing but the source system and the declared set', async () => {
      const result = await lookup.lookup(ORG_A, A_ODOO, '1');
      expect(Object.keys(result).sort()).toEqual(['contract', 'kind']);
      expect(result.kind === 'Found' && Object.keys(result.contract).sort()).toEqual(['declaredEventTypes', 'sourceSystem']);
      expect(JSON.stringify(result)).not.toMatch(/vault:|credential|_harness|sha256/);
    });
  });

  // ── 2. One round trip per outcome ─────────────────────────────────────────────────────────────────────────────
  describe('ONE SQL round trip per lookup, whatever the outcome', () => {
    it.each([
      ['Found (current)', ORG_B, B_ODOO, '1', 'Found'],
      ['Found (superseded)', ORG_A, A_ODOO, '1', 'Found'],
      ['GenerationUnknown', ORG_A, A_ODOO, '7', 'GenerationUnknown'],
      ['Unusable', ORG_A, A_BC, '2', 'Unusable'],
      ['NotFound (foreign)', ORG_A, B_ODOO, '1', 'NotFound'],
      ['NotFound (missing)', ORG_A, MISSING, '1', 'NotFound'],
    ])('%s: BEGIN, context, ONE SELECT, COMMIT', async (_l, org, conn, gen, kind) => {
      const texts: string[] = [];
      const result = await new PgConnectorContractLookup(rewriting(pool, (text, values) => (texts.push(text), { text, values }))).lookup(org, conn, gen);
      expect(result.kind).toBe(kind);
      expect(texts).toEqual([
        CONNECTOR_CONTRACT_SQL.begin, CONNECTOR_CONTRACT_SQL.setTenant, CONNECTOR_CONTRACT_SQL.selectContract,
        CONNECTOR_CONTRACT_SQL.commit,
      ]);
    });
  });

  // ── 3. Foreign tenant ≡ missing — and no generation oracle ────────────────────────────────────────────────────
  describe('a foreign tenant is indistinguishable from a missing connector, for ANY generation', () => {
    it('org A asking for the org-B connector → the one NotFound value', async () => {
      expect(await lookup.lookup(ORG_A, B_ODOO, '1')).toBe(CONTRACT_NOT_FOUND);
    });

    it('org B asking for the org-A connector, at a generation it HAS and one it does not → the same NotFound', async () => {
      expect(await lookup.lookup(ORG_B, A_ODOO, '1')).toBe(CONTRACT_NOT_FOUND);
      expect(await lookup.lookup(ORG_B, A_ODOO, '2')).toBe(CONTRACT_NOT_FOUND);
      expect(await lookup.lookup(ORG_B, A_ODOO, '77')).toBe(CONTRACT_NOT_FOUND);
    });

    it('a connector that exists nowhere → the SAME value, through the SAME statements, also COMMITted', async () => {
      const sent = (rec: { texts: string[] }) => rewriting(pool, (text, values) => (rec.texts.push(text), { text, values }));
      const foreign = { texts: [] as string[] };
      const missing = { texts: [] as string[] };
      const a = await new PgConnectorContractLookup(sent(foreign)).lookup(ORG_A, B_ODOO, '1');
      const b = await new PgConnectorContractLookup(sent(missing)).lookup(ORG_A, MISSING, '1');
      expect(a).toBe(CONTRACT_NOT_FOUND);
      expect(b).toBe(a);
      expect(foreign.texts).toEqual(missing.texts);
    });

    it('RLS alone (no predicate) under org A context lists exactly the org-A connectors and org-A history rows', async () => {
      const client = await pool.connect();
      try {
        await client.query('BEGIN READ ONLY');
        await client.query("SELECT set_config('app.current_organization_id', $1, true)", [ORG_A]);
        const { rows: connectors } = await client.query('SELECT id FROM connectors ORDER BY id');
        const { rows: history } = await client.query(
          'SELECT connector_id, fence_generation::text AS g FROM connector_event_type_declaration_generations ORDER BY connector_id, fence_generation',
        );
        await client.query('COMMIT');
        expect(connectors.map((r) => r.id)).toEqual([A_ODOO, A_BC, A_DUP]);
        // Superseded generations are readable to the own tenant; org B's row is not.
        expect(history).toEqual([
          { connector_id: A_ODOO, g: '1' }, { connector_id: A_ODOO, g: '2' },
          { connector_id: A_BC, g: '1' }, { connector_id: A_BC, g: '2' },
          { connector_id: A_DUP, g: '1' },
        ]);
      } finally {
        client.release();
      }
    });
  });

  // ── 4. No tenant context ──────────────────────────────────────────────────────────────────────────────────────
  describe('no tenant context: zero rows, safely', () => {
    it('the contract SELECT itself, without set_config, returns zero rows even for an own-tenant key', async () => {
      const { rows } = await pool.query(CONNECTOR_CONTRACT_SQL.selectContract, [A_ODOO, ORG_A, '1']);
      expect(rows).toEqual([]);
    });

    it('the history table alone, without set_config, returns zero rows', async () => {
      const { rows } = await pool.query('SELECT count(fence_generation)::int AS n FROM connector_event_type_declaration_generations');
      expect(rows).toEqual([{ n: 0 }]);
    });

    it('a lookup whose tenant context is dropped answers NotFound — never a foreign, permissive or unknown-generation contract', async () => {
      const noContext = rewriting(pool, (text, values) =>
        text === CONNECTOR_CONTRACT_SQL.setTenant ? { text: 'SELECT 1' } : { text, values },
      );
      expect(await new PgConnectorContractLookup(noContext).lookup(ORG_A, A_ODOO, '1')).toBe(CONTRACT_NOT_FOUND);
    });
  });

  // ── 5. Transaction-local context ──────────────────────────────────────────────────────────────────────────────
  describe('the tenant context is transaction-local: nothing leaks to the next borrower', () => {
    it.each([
      ['a Found lookup', ORG_A, A_ODOO, '1'],
      ['a GenerationUnknown lookup', ORG_A, A_ODOO, '9'],
      ['a NotFound lookup', ORG_A, B_ODOO, '1'],
    ])('after %s, the SAME physical connection has no context and sees zero rows', async (_label, org, conn, gen) => {
      const single = newPool(1);
      try {
        const { wrapped, clients } = recording(single);
        await new PgConnectorContractLookup(wrapped).lookup(org, conn, gen);
        expect(wrapped.connects).toBe(1);
        const next = await single.connect();
        try {
          expect(next).toBe(clients[0]);
          expect(await contextOn(next)).toMatchObject({ ctx: '<unset>', visible: 0, history: 0 });
        } finally {
          next.release();
        }
      } finally {
        await single.end();
      }
    });

    it('CONTROL: a SESSION-level context DOES outlive its transaction (so the check above can fail)', async () => {
      const single = newPool(1);
      try {
        const client = await single.connect();
        try {
          await client.query('BEGIN READ ONLY');
          await client.query("SELECT set_config('app.current_organization_id', $1, false)", [ORG_A]);
          await client.query('COMMIT');
          expect(await contextOn(client)).toMatchObject({ ctx: ORG_A, visible: 3, history: 5 });
        } finally {
          client.release(true);
        }
      } finally {
        await single.end();
      }
    });
  });

  // ── 6. Column, star and write denials ─────────────────────────────────────────────────────────────────────────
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

    it.each([
      'event_type_definitions', 'event_type_fence_generation', 'credential_ref', 'configuration', 'ues_mapping', 'enabled',
      'connector_type', 'transport_mode',
    ])('SELECT connectors.%s is refused (42501), even in its own tenant context', async (column) => {
      expect(await asTenantA(`SELECT ${column} FROM connectors WHERE id = '${A_ODOO}'`)).toEqual({ code: '42501' });
    });

    it.each(['declaration_sha256', 'opened_at', 'superseded_at'])('SELECT history.%s is refused (42501)', async (column) => {
      expect(await asTenantA(`SELECT ${column} FROM connector_event_type_declaration_generations`)).toEqual({ code: '42501' });
    });

    it.each([
      ['SELECT * on connectors', 'SELECT * FROM connectors'],
      ['SELECT * on the history', 'SELECT * FROM connector_event_type_declaration_generations'],
      ['a whole-row history reference', 'SELECT h::text FROM connector_event_type_declaration_generations h'],
      ['INSERT into connectors', `INSERT INTO connectors (organization_id, connector_type, source_system, credential_ref, transport_mode)
                  VALUES ('${ORG_A}', 'erp', 'odoo', 'vault://x', 'polling')`],
      ['UPDATE of the current declaration', `UPDATE connectors SET event_type_definitions = event_type_definitions WHERE id = '${A_ODOO}'`],
      ['DELETE from connectors', `DELETE FROM connectors WHERE id = '${A_ODOO}'`],
      ['INSERT into the history', `INSERT INTO connector_event_type_declaration_generations (organization_id, connector_id, fence_generation, event_type_definitions, declaration_sha256, opened_at)
                  VALUES ('${ORG_A}', '${A_ODOO}', 9, '[]', repeat('0', 64), now())`],
      ['UPDATE of a history declaration', `UPDATE connector_event_type_declaration_generations SET event_type_definitions = event_type_definitions WHERE connector_id = '${A_ODOO}'`],
      ['DELETE from the history', `DELETE FROM connector_event_type_declaration_generations WHERE connector_id = '${A_ODOO}'`],
      ['TRUNCATE the history', 'TRUNCATE connector_event_type_declaration_generations'],
      ['a read of another table', 'SELECT 1 FROM organizations LIMIT 1'],
    ])('%s is refused (42501)', async (_label, statement) => {
      expect(await asTenantA(statement)).toEqual({ code: '42501' });
    });

    it('the fixture is unchanged after every refused write', async () => {
      expect(declared(await lookup.lookup(ORG_A, A_ODOO, '1'))).toEqual(['sale_order_created']);
      expect(await generationOf(A_ODOO)).toBe('2');
    });
  });

  // ── 7. Database failures stay failures ────────────────────────────────────────────────────────────────────────
  describe('database / permission errors THROW — they never become NotFound, GenerationUnknown, Unusable or a refusal', () => {
    async function failureOf(target: ConnectorContractPool) {
      const outcome = await new PgConnectorContractLookup(target).lookup(ORG_A, A_ODOO, '1').then(
        (result) => ({ resolved: result }),
        (error: unknown) => ({ error }),
      );
      expect(outcome).not.toHaveProperty('resolved');
      const error = (outcome as { error: unknown }).error;
      expect(error).toBeInstanceOf(ConnectorContractLookupFailed);
      expect((error as Error).message).toBe('Connector contract lookup failed.');
      expect(() =>
        decideEventTypeContract({
          eventSourceSystem: 'odoo',
          carrier: { status: 'present', eventType: 'sale_order_created' },
          contract: error as never,
        }),
      ).toThrow();
      return error as ConnectorContractLookupFailed;
    }

    it('permission denied: the CURRENT declaration slipped into the SELECT → throws (the grant no longer allows it)', async () => {
      const current = rewriting(pool, (text, values) =>
        text === CONNECTOR_CONTRACT_SQL.selectContract
          ? { text: text.replace('h.event_type_definitions::text', 'c.event_type_definitions::text'), values }
          : { text, values },
      );
      expect((await failureOf(current)).failure).toBe('statement');
    });

    it('permission denied: the current generation slipped in → throws', async () => {
      const gen = rewriting(pool, (text, values) =>
        text === CONNECTOR_CONTRACT_SQL.selectContract
          ? { text: text.replace('SELECT c.source_system,', 'SELECT c.source_system, c.event_type_fence_generation,'), values }
          : { text, values },
      );
      expect((await failureOf(gen)).failure).toBe('statement');
    });

    it('permission denied: the history hash slipped in → throws', async () => {
      const hash = rewriting(pool, (text, values) =>
        text === CONNECTOR_CONTRACT_SQL.selectContract
          ? { text: text.replace('SELECT c.source_system,', 'SELECT c.source_system, h.declaration_sha256,'), values }
          : { text, values },
      );
      expect((await failureOf(hash)).failure).toBe('statement');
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
      expect(declared(await lookup.lookup(ORG_A, A_ODOO, '1'))).toEqual(['sale_order_created']);
      const clients = await Promise.all([pool.connect(), pool.connect(), pool.connect(), pool.connect()]);
      try {
        for (const client of clients) expect(await contextOn(client)).toMatchObject({ ctx: '<unset>', visible: 0, history: 0 });
      } finally {
        clients.forEach((c) => c.release());
      }
    });
  });
});

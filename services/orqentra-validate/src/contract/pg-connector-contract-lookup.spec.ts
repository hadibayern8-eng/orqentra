import type { PoolClient } from 'pg';
import { CONTRACT_NOT_FOUND } from './connector-event-contract';
import {
  CONNECTOR_CONTRACT_SQL,
  ConnectorContractLookupFailed,
  PgConnectorContractLookup,
} from './pg-connector-contract-lookup';

/**
 * E2 — the lookup's statements and transaction discipline, against a scripted client.
 *
 * This pins WHAT is sent, in WHAT order, on WHICH client, how the client is handed back, and that every failure is a
 * THROWN fixed error rather than a result. Whether PostgreSQL then enforces RLS, the column grant and context
 * lifetime is proved against the real orqentra_validate role in connector-contract-lookup.integration.spec.ts.
 */

const ORG = 'f0e10000-0000-4000-8000-0000000000a1';
const CONN = 'f0e1c000-0000-4000-8000-0000000000a1';
const DECLARATION_TEXT = JSON.stringify([
  { event_type: 'sale_order_created', default_category: 'commercial', default_subcategory: 'sales', default_severity: 'info' },
]);
const ROW = { source_system: 'odoo', event_type_definitions: DECLARATION_TEXT };

type Step = { rows?: Array<Record<string, unknown>>; fail?: Error };

class ScriptedClient {
  readonly sent: Array<{ text: string; values?: unknown[] }> = [];
  released: boolean | Error | undefined;
  releaseCalls = 0;
  constructor(private readonly script: Record<string, Step>) {}

  async query(text: string, values?: unknown[]) {
    this.sent.push({ text, values });
    const step = this.script[text];
    if (step?.fail) throw step.fail;
    return { rows: step?.rows ?? [] };
  }

  release(destroy?: boolean | Error) {
    this.releaseCalls += 1;
    this.released = destroy;
  }
}

function lookupWith(client: ScriptedClient) {
  const pool = {
    connects: 0,
    connect: async () => {
      pool.connects += 1;
      return client as unknown as PoolClient;
    },
  };
  return { pool, lookup: new PgConnectorContractLookup(pool) };
}

const S = CONNECTOR_CONTRACT_SQL;
const HAPPY = [
  { text: S.begin, values: undefined },
  { text: S.setTenant, values: [ORG] },
  { text: S.selectContract, values: [CONN, ORG] },
  { text: S.commit, values: undefined },
];

describe('CONNECTOR_CONTRACT_SQL — the exact statements', () => {
  it('is pinned text, every value a bound parameter', () => {
    expect(CONNECTOR_CONTRACT_SQL).toEqual({
      begin: 'BEGIN READ ONLY',
      setTenant: "SELECT set_config('app.current_organization_id', $1, true)",
      selectContract:
        'SELECT source_system, event_type_definitions::text AS event_type_definitions ' +
        'FROM connectors WHERE id = $1 AND organization_id = $2',
      commit: 'COMMIT',
      rollback: 'ROLLBACK',
    });
    expect(Object.isFrozen(CONNECTOR_CONTRACT_SQL)).toBe(true);
  });

  it('sets the tenant TRANSACTION-LOCALLY — never a session setting, never SET ROLE', () => {
    expect(S.setTenant).toMatch(/, true\)$/);
    for (const text of Object.values(S)) {
      expect(text).not.toMatch(/\bSET\s+(SESSION|ROLE|LOCAL|app\.)/i);
      expect(text).not.toMatch(/,\s*false\s*\)/i);
    }
  });

  it('selects ONLY source_system and event_type_definitions, never * or a forbidden column', () => {
    const projection = S.selectContract.slice('SELECT '.length, S.selectContract.indexOf(' FROM '));
    expect(projection).toBe('source_system, event_type_definitions::text AS event_type_definitions');
    expect(S.selectContract).not.toMatch(/\*/);
    for (const forbidden of [
      'credential_ref', 'configuration', 'ues_mapping', 'enabled', 'health', 'revision', 'secret', 'connector_type',
      'transport_mode', 'last_', 'name',
    ]) {
      expect(S.selectContract).not.toContain(forbidden);
    }
  });

  it('keys on BOTH the connector id and the explicit organization predicate (defence in depth over RLS)', () => {
    expect(S.selectContract).toMatch(/ FROM connectors WHERE id = \$1 AND organization_id = \$2$/);
  });
});

describe('PgConnectorContractLookup — one client, one READ ONLY transaction', () => {
  it('sends BEGIN READ ONLY, the local tenant context, the SELECT and COMMIT, in order, on ONE client', async () => {
    const client = new ScriptedClient({ [S.selectContract]: { rows: [ROW] } });
    const { pool, lookup } = lookupWith(client);

    const result = await lookup.lookup(ORG, CONN);
    expect(result.kind).toBe('Found');
    if (result.kind === 'Found') {
      expect(result.contract.sourceSystem).toBe('odoo');
      expect([...result.contract.declaredEventTypes]).toEqual(['sale_order_created']);
    }
    expect(client.sent).toEqual(HAPPY);
    expect(pool.connects).toBe(1);
    expect(client.releaseCalls).toBe(1);
    expect(client.released).toBe(false);
  });

  it('never puts a value into SQL text', async () => {
    const client = new ScriptedClient({});
    await lookupWith(client).lookup.lookup(ORG, CONN);
    for (const { text } of client.sent) {
      expect(text).not.toContain(ORG);
      expect(text).not.toContain(CONN);
    }
  });

  it('zero rows → the one NotFound value, still COMMITted, client returned', async () => {
    const client = new ScriptedClient({});
    expect(await lookupWith(client).lookup.lookup(ORG, CONN)).toBe(CONTRACT_NOT_FOUND);
    expect(client.sent).toEqual(HAPPY);
    expect(client.released).toBe(false);
  });

  it.each([
    ['an empty declaration', '[]', 'empty'],
    ['the V007 object default', '{}', 'not_array'],
    ['a blank entry', '[{"event_type":"  "}]', 'event_type_blank'],
    ['JSON null', 'null', 'not_array'],
  ])('a visible row with %s → Unusable (a data fact, COMMITted — not an infrastructure error)', async (_l, text, defect) => {
    const client = new ScriptedClient({ [S.selectContract]: { rows: [{ source_system: 'odoo', event_type_definitions: text }] } });
    expect(await lookupWith(client).lookup.lookup(ORG, CONN)).toEqual({ kind: 'Unusable', sourceSystem: 'odoo', defect });
    expect(client.sent).toEqual(HAPPY);
    expect(client.released).toBe(false);
  });

  it('the event type definitions are parsed from TEXT, so a process-global jsonb parser cannot change the facts', async () => {
    // A row whose column already arrived parsed (i.e. the ::text cast was removed) is a row-shape fault.
    const client = new ScriptedClient({
      [S.selectContract]: { rows: [{ source_system: 'odoo', event_type_definitions: JSON.parse(DECLARATION_TEXT) }] },
    });
    await expect(lookupWith(client).lookup.lookup(ORG, CONN)).rejects.toBeInstanceOf(ConnectorContractLookupFailed);
  });
});

describe('PgConnectorContractLookup — input contract', () => {
  it.each([
    ['upper-case UUID', 'F0E1C000-0000-4000-8000-0000000000A1'],
    ['not a UUID', 'conn-erp-001'],
    ['empty', ''],
    ['braced UUID', `{${CONN}}`],
    ['a number', 7],
  ])('a non-canonical connector id (%s) → NotFound without touching the pool', async (_label, connectorId) => {
    const client = new ScriptedClient({ [S.selectContract]: { rows: [ROW] } });
    const { pool, lookup } = lookupWith(client);
    expect(await lookup.lookup(ORG, connectorId as string)).toBe(CONTRACT_NOT_FOUND);
    expect(pool.connects).toBe(0);
  });

  it.each([
    ['upper-case', ORG.toUpperCase()],
    ['empty', ''],
    ['not a UUID', 'org-test-001'],
    ['undefined', undefined],
  ])('a non-canonical VERIFIED organization (%s) THROWS before any connection — never NotFound', async (_label, org) => {
    const client = new ScriptedClient({});
    const { pool, lookup } = lookupWith(client);
    const error = await lookup.lookup(org as string, CONN).catch((e: unknown) => e);
    expect(error).toBeInstanceOf(ConnectorContractLookupFailed);
    expect((error as ConnectorContractLookupFailed).failure).toBe('organization_not_canonical');
    expect(pool.connects).toBe(0);
  });
});

describe('PgConnectorContractLookup — every infrastructure failure THROWS, never a result', () => {
  const CANARY = 'CANARY-pg-5d1a';
  const pgError = (code: string) => Object.assign(new Error(`ERROR: ${CANARY} ${ORG} password=hunter2`), { code });

  const expectFailed = async (lookup: PgConnectorContractLookup, failure: string) => {
    const error = await lookup.lookup(ORG, CONN).then(
      (result) => ({ resolvedWith: result }),
      (e: unknown) => e,
    );
    expect(error).toBeInstanceOf(ConnectorContractLookupFailed);
    expect((error as ConnectorContractLookupFailed).failure).toBe(failure);
    expect((error as Error).message).toBe('Connector contract lookup failed.');
    expect(String((error as Error).stack)).not.toContain(CANARY);
    expect(JSON.stringify(error)).not.toContain(CANARY);
    expect((error as { cause?: unknown }).cause).toBeUndefined();
  };

  it('pool.connect() failing (unavailable, auth) → fixed connect failure, no driver text', async () => {
    const lookup = new PgConnectorContractLookup({ connect: async () => { throw pgError('08006'); } });
    await expectFailed(lookup, 'connect');
  });

  it.each([
    ['the tenant context (22P02 malformed context)', S.setTenant, 2, '22P02'],
    ['the SELECT (42501 permission denied)', S.selectContract, 3, '42501'],
    ['the SELECT (57014 statement timeout)', S.selectContract, 3, '57014'],
    ['the SELECT (08006 connection lost)', S.selectContract, 3, '08006'],
    ['COMMIT', S.commit, 4, '40001'],
  ])('a failure in %s → ROLLBACK on the same client, fixed error, client returned', async (_l, failing, before, code) => {
    const client = new ScriptedClient({ [S.selectContract]: { rows: [ROW] }, [failing]: { fail: pgError(code) } });
    await expectFailed(lookupWith(client).lookup, 'statement');
    expect(client.sent.slice(0, before)).toEqual(HAPPY.slice(0, before));
    expect(client.sent[before]).toEqual({ text: S.rollback, values: undefined });
    expect(client.sent).toHaveLength(before + 1);
    expect(client.released).toBe(false);
  });

  it.each([
    ['two rows', [ROW, ROW]],
    ['source_system missing', [{ event_type_definitions: DECLARATION_TEXT }]],
    ['source_system not text', [{ source_system: 7, event_type_definitions: DECLARATION_TEXT }]],
    ['event_type_definitions missing', [{ source_system: 'odoo' }]],
    ['event_type_definitions SQL NULL', [{ source_system: 'odoo', event_type_definitions: null }]],
    ['event_type_definitions not JSON text', [{ source_system: 'odoo', event_type_definitions: '[{' }]],
  ])('an unexpected row shape (%s) THROWS — rolled back, never COMMITted, never NotFound/Unusable', async (_l, rows) => {
    const client = new ScriptedClient({ [S.selectContract]: { rows } });
    await expectFailed(lookupWith(client).lookup, 'row_shape');
    expect(client.sent.map((s) => s.text)).toEqual([S.begin, S.setTenant, S.selectContract, S.rollback]);
    expect(client.released).toBe(false);
  });

  it('a failed ROLLBACK DESTROYS the client — its transaction state is unknown', async () => {
    const client = new ScriptedClient({ [S.selectContract]: { fail: pgError('08006') }, [S.rollback]: { fail: pgError('08006') } });
    await expectFailed(lookupWith(client).lookup, 'rollback');
    expect(client.released).toBe(true);
    expect(client.releaseCalls).toBe(1);
  });

  it('a failed BEGIN sends nothing further and DESTROYS the client', async () => {
    const client = new ScriptedClient({ [S.begin]: { fail: pgError('08006') } });
    await expectFailed(lookupWith(client).lookup, 'begin');
    expect(client.sent.map((s) => s.text)).toEqual([S.begin]);
    expect(client.released).toBe(true);
    expect(client.releaseCalls).toBe(1);
  });
});

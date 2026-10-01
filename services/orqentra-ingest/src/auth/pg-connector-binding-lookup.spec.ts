import type { PoolClient } from 'pg';
import {
  CONNECTOR_BINDING_SQL,
  ConnectorBindingLookupFailed,
  PgConnectorBindingLookup,
} from './pg-connector-binding-lookup';

/**
 * Item 12, S3b — the lookup's transaction discipline, against a scripted client.
 *
 * This pins WHAT is sent, in WHAT order, on WHICH client, and how the client is handed back. Whether
 * PostgreSQL then enforces RLS and clears the context is proved against the real restricted role in
 * connector-binding.integration.spec.ts.
 */

const ORG = 'f0e10000-0000-4000-8000-0000000000a1';
const CONN = 'f0e1c000-0000-4000-8000-0000000000a1';

type Step = { rows?: Array<Record<string, unknown>>; fail?: Error };

class ScriptedClient {
  readonly sent: Array<{ text: string; values?: unknown[] }> = [];
  released: boolean | Error | undefined = 'never' as unknown as undefined;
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
  const pool = { connects: 0, connect: async () => { pool.connects += 1; return client as unknown as PoolClient; } };
  return { pool, lookup: new PgConnectorBindingLookup(pool) };
}

const S = CONNECTOR_BINDING_SQL;
const HAPPY_SEQUENCE = [
  { text: S.begin, values: undefined },
  { text: S.setTenant, values: [ORG] },
  { text: S.selectConnector, values: [CONN, ORG] },
  { text: S.commit, values: undefined },
];

describe('CONNECTOR_BINDING_SQL — the exact statements', () => {
  it('is pinned text, with every value a bound parameter', () => {
    expect(CONNECTOR_BINDING_SQL).toEqual({
      begin: 'BEGIN READ ONLY',
      setTenant: "SELECT set_config('app.current_organization_id', $1, true)",
      selectConnector:
        'SELECT enabled, source_system, event_type_fence_generation::text AS event_type_fence_generation FROM connectors WHERE id = $1 AND organization_id = $2',
      commit: 'COMMIT',
      rollback: 'ROLLBACK',
    });
    expect(Object.isFrozen(CONNECTOR_BINDING_SQL)).toBe(true);
  });

  it('sets the tenant TRANSACTION-LOCALLY — never a session setting, never SET ROLE', () => {
    expect(S.setTenant).toMatch(/, true\)$/);
    for (const text of Object.values(S)) {
      expect(text).not.toMatch(/\bSET\s+(SESSION|ROLE|app\.)/i);
      expect(text).not.toMatch(/, false\)/);
    }
  });
});

describe('PgConnectorBindingLookup — one client, one transaction', () => {
  it('sends BEGIN, the local tenant context, the SELECT and COMMIT, in order, on ONE client', async () => {
    const client = new ScriptedClient({ [S.selectConnector]: { rows: [{ enabled: true, source_system: 'odoo', event_type_fence_generation: '7' }] } });
    const { pool, lookup } = lookupWith(client);

    expect(await lookup.findConnector(ORG, CONN)).toEqual({ enabled: true, sourceSystem: 'odoo', eventTypeFenceGeneration: '7' });
    expect(client.sent).toEqual(HAPPY_SEQUENCE);
    expect(pool.connects).toBe(1);
    expect(client.releaseCalls).toBe(1);
    expect(client.released).toBe(false);
  });

  it('never puts a value into SQL text', async () => {
    const client = new ScriptedClient({});
    await lookupWith(client).lookup.findConnector(ORG, CONN);
    for (const { text } of client.sent) {
      expect(text).not.toContain(ORG);
      expect(text).not.toContain(CONN);
    }
  });

  it('answers null for no row, still COMMITs, and returns the client', async () => {
    const client = new ScriptedClient({});
    expect(await lookupWith(client).lookup.findConnector(ORG, CONN)).toBeNull();
    expect(client.sent).toEqual(HAPPY_SEQUENCE);
    expect(client.released).toBe(false);
  });
});

describe('PgConnectorBindingLookup — every failure after BEGIN is rolled back on the same client', () => {
  const CANARY = 'CANARY-pg-3a7e';
  const pgError = () => Object.assign(new Error(`ERROR: ${CANARY} ${ORG}`), { code: '57014' });

  it.each([
    ['the tenant context', S.setTenant, 2],
    ['the SELECT', S.selectConnector, 3],
    ['COMMIT', S.commit, 4],
  ])('a failure in %s → ROLLBACK, fixed error, client returned', async (_label, failing, sentBeforeRollback) => {
    const client = new ScriptedClient({
      [S.selectConnector]: { rows: [{ enabled: true, source_system: 'odoo', event_type_fence_generation: '7' }] },
      [failing]: { fail: pgError() },
    });
    const error = await lookupWith(client).lookup.findConnector(ORG, CONN).catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ConnectorBindingLookupFailed);
    expect((error as Error).message).toBe('Connector binding lookup failed.');
    expect(String((error as Error).stack)).not.toContain(CANARY);
    expect(client.sent.slice(0, sentBeforeRollback)).toEqual(HAPPY_SEQUENCE.slice(0, sentBeforeRollback));
    expect(client.sent[sentBeforeRollback]).toEqual({ text: S.rollback, values: undefined });
    expect(client.sent).toHaveLength(sentBeforeRollback + 1);
    expect(client.released).toBe(false);
  });

  it.each([
    ['two rows', [{ enabled: true, source_system: 'odoo', event_type_fence_generation: '7' }, { enabled: true, source_system: 'odoo', event_type_fence_generation: '7' }]],
    ['enabled as text', [{ enabled: 'true', source_system: 'odoo', event_type_fence_generation: '7' }]],
    ['source_system missing', [{ enabled: true, event_type_fence_generation: '7' }]],
    // H1c-F4: a generation that is not a canonical positive BIGINT decimal is corrupt state - a FAILURE (503),
    // never a fence answer, never coerced.
    ['fence generation missing', [{ enabled: true, source_system: 'odoo' }]],
    ['fence generation as a number', [{ enabled: true, source_system: 'odoo', event_type_fence_generation: 7 }]],
    ['fence generation zero', [{ enabled: true, source_system: 'odoo', event_type_fence_generation: '0' }]],
    ['fence generation negative', [{ enabled: true, source_system: 'odoo', event_type_fence_generation: '-7' }]],
    ['fence generation above BIGINT', [{ enabled: true, source_system: 'odoo', event_type_fence_generation: '9223372036854775808' }]],
  ])('an unexpected row shape (%s) is a failure, rolled back, never COMMITted', async (_label, rows) => {
    const client = new ScriptedClient({ [S.selectConnector]: { rows } });
    await expect(lookupWith(client).lookup.findConnector(ORG, CONN)).rejects.toBeInstanceOf(ConnectorBindingLookupFailed);
    expect(client.sent.map((s) => s.text)).toEqual([S.begin, S.setTenant, S.selectConnector, S.rollback]);
    expect(client.released).toBe(false);
  });

  it('a failed ROLLBACK DESTROYS the client — its transaction state is unknown', async () => {
    const client = new ScriptedClient({ [S.selectConnector]: { fail: pgError() }, [S.rollback]: { fail: pgError() } });
    await expect(lookupWith(client).lookup.findConnector(ORG, CONN)).rejects.toBeInstanceOf(ConnectorBindingLookupFailed);
    expect(client.released).toBe(true);
  });

  it('a failed BEGIN sends nothing further and DESTROYS the client', async () => {
    const client = new ScriptedClient({ [S.begin]: { fail: pgError() } });
    await expect(lookupWith(client).lookup.findConnector(ORG, CONN)).rejects.toBeInstanceOf(ConnectorBindingLookupFailed);
    expect(client.sent.map((s) => s.text)).toEqual([S.begin]);
    expect(client.released).toBe(true);
    expect(client.releaseCalls).toBe(1);
  });
});

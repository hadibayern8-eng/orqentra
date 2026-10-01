import { Logger } from '@nestjs/common';
import {
  BoundConnectorRow,
  ConnectorBinder,
  ConnectorBindingLookup,
  ConnectorBindingRejection,
  ConnectorBindingRequest,
  ConnectorBindingResult,
} from './connector-binding';
import type { VerifiedServicePrincipal } from './service-token-verifier';

/**
 * Item 12, S3b — the binder's decisions, with the database replaced by a recording lookup.
 * The real-PostgreSQL behaviour of the lookup is proved separately, as the restricted
 * orqentra_ingest role, in connector-binding.integration.spec.ts.
 */

const ORG_A = 'f0e10000-0000-4000-8000-0000000000a1';
const ORG_B = 'f0e20000-0000-4000-8000-0000000000b2';
const CONN = 'f0e1c000-0000-4000-8000-0000000000a1';

function principal(organizationId = ORG_A): VerifiedServicePrincipal {
  return Object.freeze({
    organizationId,
    subject: 'orqentra-api-connector-dispatch',
    tokenId: 'jti-1',
    expiresAt: new Date('2026-09-28T12:05:00Z'),
  });
}

function request(overrides: Partial<Record<keyof ConnectorBindingRequest, unknown>> = {}): ConnectorBindingRequest {
  return { organizationId: ORG_A, connectorId: CONN, sourceSystem: 'odoo', ...overrides };
}

class RecordingLookup implements ConnectorBindingLookup {
  readonly calls: Array<[string, string]> = [];
  constructor(private readonly answer: () => Promise<BoundConnectorRow | null>) {}
  findConnector(organizationId: string, connectorId: string) {
    this.calls.push([organizationId, connectorId]);
    return this.answer();
  }
}

const found = (row: BoundConnectorRow = { enabled: true, sourceSystem: 'odoo', eventTypeFenceGeneration: '7' }) =>
  new RecordingLookup(async () => row);

function expectRejected(result: ConnectorBindingResult, rejection: ConnectorBindingRejection) {
  expect(result).toEqual({ ok: false, rejection });
}

describe('ConnectorBinder — success', () => {
  it('binds an enabled connector of the token’s own organization with the exact source system', async () => {
    const lookup = found();
    const result = await new ConnectorBinder(lookup).bind(principal(), request());

    expect(result).toEqual({
      ok: true,
      binding: { organizationId: ORG_A, connectorId: CONN, sourceSystem: 'odoo', eventTypeFenceGeneration: '7' },
    });
    expect(result.ok && Object.isFrozen(result.binding)).toBe(true);
    expect(lookup.calls).toEqual([[ORG_A, CONN]]);
  });
});

describe('ConnectorBinder — the request organization is equality-only, and checked before the database', () => {
  it.each([
    ['another organization', ORG_B],
    ['the same id in upper case', ORG_A.toUpperCase()],
    ['a trailing space', `${ORG_A} `],
    ['a leading space', ` ${ORG_A}`],
    ['braces', `{${ORG_A}}`],
    ['the empty string', ''],
    ['undefined', undefined],
    ['null', null],
    ['a number', 1],
    ['an array holding the id', [ORG_A]],
  ])('rejects %s without touching the lookup', async (_label, organizationId) => {
    const lookup = found();
    expectRejected(
      await new ConnectorBinder(lookup).bind(principal(), request({ organizationId })),
      ConnectorBindingRejection.OrganizationMismatch,
    );
    expect(lookup.calls).toEqual([]);
  });

  it('checks the organization BEFORE the connector id and source system', async () => {
    const lookup = found();
    expectRejected(
      await new ConnectorBinder(lookup).bind(
        principal(),
        request({ organizationId: ORG_B, connectorId: 'not-a-uuid', sourceSystem: '' }),
      ),
      ConnectorBindingRejection.OrganizationMismatch,
    );
    expect(lookup.calls).toEqual([]);
  });

  it('looks up under the TOKEN organization — the only value it ever passes', async () => {
    const lookup = found();
    await new ConnectorBinder(lookup).bind(principal(ORG_B), request({ organizationId: ORG_B }));
    expect(lookup.calls).toEqual([[ORG_B, CONN]]);
  });
});

describe('ConnectorBinder — malformed identity never reaches the database', () => {
  it.each([
    ['upper case', CONN.toUpperCase()],
    ['braces', `{${CONN}}`],
    ['no hyphens', CONN.replace(/-/g, '')],
    ['whitespace', ` ${CONN}`],
    ['SQL text', "' OR 1=1 --"],
    ['the empty string', ''],
    ['a number', 7],
    ['undefined', undefined],
  ])('rejects a connector id with %s', async (_label, connectorId) => {
    const lookup = found();
    expectRejected(
      await new ConnectorBinder(lookup).bind(principal(), request({ connectorId })),
      ConnectorBindingRejection.MalformedConnectorId,
    );
    expect(lookup.calls).toEqual([]);
  });

  it.each([
    ['the empty string', ''],
    ['a number', 1],
    ['undefined', undefined],
    ['an array', ['odoo']],
  ])('rejects a source system that is %s', async (_label, sourceSystem) => {
    const lookup = found();
    expectRejected(
      await new ConnectorBinder(lookup).bind(principal(), request({ sourceSystem })),
      ConnectorBindingRejection.MalformedSourceSystem,
    );
    expect(lookup.calls).toEqual([]);
  });

  it.each([
    ['an upper-case organization', principal(ORG_A.toUpperCase())],
    ['no organization', { ...principal(), organizationId: undefined } as unknown as VerifiedServicePrincipal],
    ['no principal at all', undefined as unknown as VerifiedServicePrincipal],
  ])('refuses a principal with %s', async (_label, p) => {
    const lookup = found();
    expectRejected(
      await new ConnectorBinder(lookup).bind(p, request({ organizationId: p?.organizationId })),
      ConnectorBindingRejection.InvalidPrincipal,
    );
    expect(lookup.calls).toEqual([]);
  });
});

describe('ConnectorBinder — persisted state decides', () => {
  it('reports a connector the organization does not have as not found', async () => {
    expectRejected(
      await new ConnectorBinder(new RecordingLookup(async () => null)).bind(principal(), request()),
      ConnectorBindingRejection.ConnectorNotFound,
    );
  });

  it('refuses a disabled connector', async () => {
    expectRejected(
      await new ConnectorBinder(found({ enabled: false, sourceSystem: 'odoo', eventTypeFenceGeneration: '7' })).bind(principal(), request()),
      ConnectorBindingRejection.ConnectorDisabled,
    );
  });

  it.each([
    ['another system', 'dynamics365_business_central'],
    ['different case', 'Odoo'],
    ['a trailing space', 'odoo '],
    ['a prefix', 'odo'],
  ])('refuses a source system that is %s', async (_label, sourceSystem) => {
    expectRejected(
      await new ConnectorBinder(found()).bind(principal(), request({ sourceSystem })),
      ConnectorBindingRejection.SourceSystemMismatch,
    );
  });

  it('reports the PERSISTED source system on success', async () => {
    const result = await new ConnectorBinder(found({ enabled: true, sourceSystem: 'odoo', eventTypeFenceGeneration: '7' })).bind(principal(), request());
    expect(result.ok && result.binding.sourceSystem).toBe('odoo');
  });
});

describe('ConnectorBinder — a lookup failure is never a success and never leaks', () => {
  const CANARY = 'CANARY-db-91c4';

  it('turns a thrown lookup into Unavailable without repeating its message', async () => {
    const lookup = new RecordingLookup(async () => {
      throw new Error(`relation "connectors" ${CANARY} password=secret host=db`);
    });
    const result = await new ConnectorBinder(lookup).bind(principal(), request());
    expectRejected(result, ConnectorBindingRejection.Unavailable);
    expect(JSON.stringify(result)).not.toContain(CANARY);
  });

  it('rejected request values reach no log channel and no result', async () => {
    const captured: string[] = [];
    const capture = (...args: unknown[]) => { captured.push(args.map(String).join(' ')); };
    const spies = [
      ...(['log', 'info', 'warn', 'error', 'debug'] as const).map((m) => jest.spyOn(console, m).mockImplementation(capture)),
      ...(['log', 'warn', 'error', 'debug', 'verbose'] as const).map((m) => jest.spyOn(Logger.prototype, m).mockImplementation(capture)),
      jest.spyOn(process.stdout, 'write').mockImplementation((c: unknown) => { capture(String(c)); return true; }),
      jest.spyOn(process.stderr, 'write').mockImplementation((c: unknown) => { capture(String(c)); return true; }),
    ];
    const results: ConnectorBindingResult[] = [];
    try {
      const binder = new ConnectorBinder(found());
      results.push(await binder.bind(principal(), request({ organizationId: `${CANARY}-org` })));
      results.push(await binder.bind(principal(), request({ connectorId: `${CANARY}-conn` })));
      results.push(await binder.bind(principal(), request({ sourceSystem: `${CANARY}-src` })));
    } finally {
      spies.forEach((s) => s.mockRestore());
    }
    expect(results.map((r) => r.ok)).toEqual([false, false, false]);
    expect(JSON.stringify(results)).not.toContain(CANARY);
    expect(captured).toEqual([]);
  });
});

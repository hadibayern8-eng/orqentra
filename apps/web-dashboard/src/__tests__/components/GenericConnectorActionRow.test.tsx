import { describe, it, expect, vi, beforeEach } from 'vitest';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { render, screen, waitFor, within, act } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { GenericConnectorActionRow } from '@/components/GenericConnectorActionRow';
import * as AuthModule from '@/context/AuthContext';
import * as readApi from '@/services/connectorReadApi';
import * as executionApi from '@/services/connectorExecutionApi';
import * as declarationApi from '@/services/connectorDeclarationApi';
import { ApiError } from '@/auth/apiClient';
import type { Connector } from '@/types/connector';
import type {
  ConnectorDiscoveryResult, ConnectorSyncExecutionResult, ConnectorTestConnectionResult,
} from '@/types/connectorExecution';

/**
 * AF-4 — THE GENERIC, CAPABILITY-DRIVEN CONNECTOR ACTION ROW.
 *
 * Every expectation here is derived from a MOCKED per-connector capabilities response. Nothing asserts a source
 * system's action list: Business Central's Test / Discovery / Sync, and its lack of Backfill and Polling, must fall
 * out of the capability answer, so the Business Central cases below use the real source_system string precisely to
 * prove that the string itself decides nothing.
 */

vi.mock('@/context/AuthContext', () => ({ useAuth: vi.fn() }));
vi.mock('@/services/connectorReadApi', () => ({
  getConnectorCapabilities: vi.fn(),
  getConnectorSyncHistory: vi.fn(),
  getConnectorDiscovery: vi.fn(),
}));
vi.mock('@/services/connectorExecutionApi', () => ({
  testConnectorConnection: vi.fn(),
  runConnectorDiscovery: vi.fn(),
  syncConnectorNow: vi.fn(),
  backfillConnector: vi.fn(),
}));
vi.mock('@/services/connectorDeclarationApi', () => ({
  readConnectorEventTypeDefinitions: vi.fn(),
  replaceConnectorEventTypeDefinitions: vi.fn(),
}));

const BC_SOURCE = 'dynamics365_business_central';
const BC_A = 'bcbcbcbc-0000-4000-8000-00000000000a';
const BC_B = 'bcbcbcbc-0000-4000-8000-00000000000b';
const BC_CAPABILITIES = ['discovery', 'incremental_sync', 'sync', 'test_connection'];

function connector(overrides: Partial<Connector> = {}): Connector {
  return {
    connector_id: BC_A,
    organization_id: '00000000-0000-0000-0000-000000000001',
    connector_type: 'erp',
    source_system: BC_SOURCE,
    auth_method: 'oauth2_client_credentials',
    transport_mode: 'polling',
    polling_interval_sec: 300,
    version: '1.0.0',
    enabled: true,
    backfill_supported: true,
    incremental_sync_supported: true,
    data_retention_policy: null,
    sync_log_retention_days: null,
    created_at: '2026-10-01T00:00:00Z',
    updated_at: '2026-10-01T00:00:00Z',
    health: {
      health_status: 'healthy', last_successful_sync_at: null, last_error: null,
      events_ingested_today: 0, records_fetched_today: 0, duplicates_skipped_today: 0, consecutive_failures: 0,
    },
    ...overrides,
  };
}

function signedInAs(role: string | null) {
  vi.mocked(AuthModule.useAuth).mockReturnValue({
    status: 'authenticated',
    user: role === null ? null : {
      userId: '10000000-0000-0000-0000-000000000001',
      organizationId: '00000000-0000-0000-0000-000000000001',
      role, platformRole: null,
    },
  } as never);
}

/** Capability answers keyed by connector_id — a per-instance response, as the backend gives. */
function capabilitiesById(map: Record<string, string[]>) {
  vi.mocked(readApi.getConnectorCapabilities).mockImplementation(async (id: string) => {
    if (!(id in map)) throw new ApiError('Request failed: 404', 404);
    return { connector_id: id, source_system: 'ignored', connector_type: 'erp', capabilities: map[id] };
  });
}

const op = { started_at: '2026-10-05T10:00:00Z', completed_at: '2026-10-05T10:00:05Z', message: null, warnings: [] as string[] };
const testResult = (id: string, o: Partial<ConnectorTestConnectionResult> = {}): ConnectorTestConnectionResult => ({
  connector_id: id, source_system: BC_SOURCE, operation: 'test_connection', status: 'succeeded', source_version: null, ...op, ...o,
});
const discoveryResult = (id: string, o: Partial<ConnectorDiscoveryResult> = {}): ConnectorDiscoveryResult => ({
  connector_id: id, source_system: BC_SOURCE, operation: 'discovery', status: 'succeeded', entities: [],
  entities_discovered: 4, entities_recommended_for_sync: 3, source_version: null, event_type_coverage: null, ...op, ...o,
});
const syncResult = (id: string, o: Partial<ConnectorSyncExecutionResult> = {}): ConnectorSyncExecutionResult => ({
  connector_id: id, source_system: BC_SOURCE, operation: 'sync', status: 'succeeded', run_id: 'run-1',
  records_fetched: 10, events_published: 7, duplicates_skipped: 3, failed_records: 0, ...op, ...o,
});

function deferred<T>() {
  let resolveFn!: (v: T) => void;
  const promise = new Promise<T>(r => { resolveFn = r; });
  return { promise, resolve: resolveFn };
}

function renderRows(rows: Connector[], handlers: { onRefresh?: () => void; onLatestSync?: (at: string) => void } = {}) {
  const onRefresh = handlers.onRefresh ?? vi.fn();
  const onLatestSync = handlers.onLatestSync ?? vi.fn();
  const utils = render(
    <FluentProvider theme={webLightTheme}>
      {rows.map(c => (
        <GenericConnectorActionRow key={c.connector_id} c={c} onRefresh={onRefresh} onLatestSync={onLatestSync} />
      ))}
    </FluentProvider>,
  );
  return { ...utils, onRefresh, onLatestSync };
}

const rowOf = (id: string) => within(screen.getByTestId(`generic-actions-${id}`));

async function loaded(id = BC_A) {
  await waitFor(() => expect(screen.queryByTestId('generic-capabilities-loading')).not.toBeInTheDocument());
  return rowOf(id);
}

beforeEach(() => {
  vi.mocked(readApi.getConnectorCapabilities).mockReset();
  vi.mocked(executionApi.testConnectorConnection).mockReset();
  vi.mocked(executionApi.runConnectorDiscovery).mockReset();
  vi.mocked(executionApi.syncConnectorNow).mockReset();
  vi.mocked(executionApi.backfillConnector).mockReset();
  vi.mocked(declarationApi.replaceConnectorEventTypeDefinitions).mockReset();
  vi.mocked(declarationApi.readConnectorEventTypeDefinitions).mockReset();
  signedInAs('admin');
});

const TEST_BTN = /test connection/i;
const DISCOVERY_BTN = /run discovery/i;
const SYNC_BTN = /sync now/i;

// ── Capability matrix ───────────────────────────────────────────────────────

describe('operations come from the per-connector capability response', () => {
  it.each([
    [['test_connection'], [TEST_BTN], [DISCOVERY_BTN, SYNC_BTN]],
    [['discovery'], [DISCOVERY_BTN], [TEST_BTN, SYNC_BTN]],
    [['sync'], [SYNC_BTN], [TEST_BTN, DISCOVERY_BTN]],
    [['sync', 'test_connection'], [TEST_BTN, SYNC_BTN], [DISCOVERY_BTN]],
    [['discovery', 'sync', 'test_connection'], [TEST_BTN, DISCOVERY_BTN, SYNC_BTN], []],
  ])('%j offers exactly the matching actions', async (caps, present, absent) => {
    capabilitiesById({ [BC_A]: caps });
    renderRows([connector()]);
    const row = await loaded();
    for (const name of present) expect(row.getByRole('button', { name })).toBeInTheDocument();
    for (const name of absent) expect(row.queryByRole('button', { name })).not.toBeInTheDocument();
  });

  it('an empty capability set offers no operation at all', async () => {
    capabilitiesById({ [BC_A]: [] });
    renderRows([connector()]);
    const row = await loaded();
    expect(row.queryAllByRole('button')).toHaveLength(0);
    expect(screen.queryByTestId('generic-operation-actions')).not.toBeInTheDocument();
  });

  it('asks for capabilities exactly once, for this connector id', async () => {
    capabilitiesById({ [BC_A]: BC_CAPABILITIES });
    renderRows([connector()]);
    await loaded();
    expect(readApi.getConnectorCapabilities).toHaveBeenCalledTimes(1);
    expect(vi.mocked(readApi.getConnectorCapabilities).mock.calls[0]).toEqual([BC_A]);
  });

  it('an unknown future connector with no adapter UI still renders its supported actions', async () => {
    const future = connector({ connector_id: 'f0f0f0f0-0000-4000-8000-000000000001', source_system: 'zeta_system', connector_type: 'industrial' });
    capabilitiesById({ [future.connector_id]: ['test_connection', 'sync', 'quantum_entanglement'] });
    renderRows([future]);
    const row = await loaded(future.connector_id);
    expect(row.getByRole('button', { name: TEST_BTN })).toBeInTheDocument();
    expect(row.getByRole('button', { name: SYNC_BTN })).toBeInTheDocument();
    expect(row.getAllByRole('button')).toHaveLength(2);
  });

  it('backfill, polling, webhook and grpc_streaming never become row buttons — even with transport_mode polling', async () => {
    capabilitiesById({ [BC_A]: ['backfill', 'grpc_streaming', 'incremental_sync', 'polling', 'webhook'] });
    const { container } = renderRows([connector({ transport_mode: 'polling', backfill_supported: true })]);
    const row = await loaded();
    expect(row.queryAllByRole('button')).toHaveLength(0);
    expect(container.textContent).not.toMatch(/backfill|rebuild|polling|schedul/i);
  });
});

// ── Business Central ────────────────────────────────────────────────────────

describe('Business Central, derived from its capability response', () => {
  it('test_connection + discovery + sync + incremental_sync -> Test, Discovery, Sync; no Backfill, no Polling', async () => {
    capabilitiesById({ [BC_A]: BC_CAPABILITIES });
    // Registration flags that WOULD suggest backfill/polling if anything inferred from them.
    const { container } = renderRows([connector({ backfill_supported: true, transport_mode: 'polling' })]);
    const row = await loaded();
    expect(row.getByRole('button', { name: TEST_BTN })).toBeInTheDocument();
    expect(row.getByRole('button', { name: DISCOVERY_BTN })).toBeInTheDocument();
    expect(row.getByRole('button', { name: SYNC_BTN })).toBeInTheDocument();
    expect(row.getAllByRole('button')).toHaveLength(3);
    expect(container.textContent).not.toMatch(/backfill|rebuild|polling|schedul/i);
  });

  it('incremental_sync is one ordinary Sync button, described by its hint — not a second button', async () => {
    capabilitiesById({ [BC_A]: BC_CAPABILITIES });
    renderRows([connector()]);
    const row = await loaded();
    expect(row.getAllByRole('button', { name: /sync/i })).toHaveLength(1);
    expect(row.getByTestId('generic-action-hint')).toHaveTextContent('Sync Now fetches recent changes.');
  });

  it('without incremental_sync the hint makes no incremental claim', async () => {
    capabilitiesById({ [BC_A]: ['sync'] });
    renderRows([connector()]);
    const row = await loaded();
    expect(row.getByTestId('generic-action-hint')).toHaveTextContent('Sync Now runs a manual sync.');
  });

  it('the same source_system with a different capability answer renders differently', async () => {
    capabilitiesById({ [BC_A]: ['test_connection'] });
    renderRows([connector()]);
    const row = await loaded();
    expect(row.getAllByRole('button')).toHaveLength(1);
  });
});

// ── Capability load failure ─────────────────────────────────────────────────

describe('capability load failure fails closed', () => {
  it('a server error shows no guessed actions and offers an explicit Retry', async () => {
    vi.mocked(readApi.getConnectorCapabilities).mockRejectedValueOnce(new ApiError('Request failed: 500', 500));
    renderRows([connector()]);
    const alert = await screen.findByTestId('generic-capabilities-error');
    expect(alert).toHaveAttribute('role', 'alert');
    expect(screen.queryByRole('button', { name: TEST_BTN })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: DISCOVERY_BTN })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: SYNC_BTN })).not.toBeInTheDocument();
    expect(readApi.getConnectorCapabilities).toHaveBeenCalledTimes(1);

    capabilitiesById({ [BC_A]: BC_CAPABILITIES });
    await userEvent.click(screen.getByRole('button', { name: /retry/i }));
    expect(await screen.findByRole('button', { name: TEST_BTN })).toBeInTheDocument();
    expect(readApi.getConnectorCapabilities).toHaveBeenCalledTimes(2);
  });

  it('a network failure is not retried automatically', async () => {
    vi.mocked(readApi.getConnectorCapabilities).mockRejectedValue(new TypeError('network'));
    renderRows([connector()]);
    await screen.findByTestId('generic-capabilities-error');
    await act(async () => { await new Promise(r => setTimeout(r, 50)); });
    expect(readApi.getConnectorCapabilities).toHaveBeenCalledTimes(1);
  });

  it('403: denied safely, no Retry, no actions', async () => {
    vi.mocked(readApi.getConnectorCapabilities).mockRejectedValue(new ApiError('x', 403));
    renderRows([connector()]);
    const alert = await screen.findByTestId('generic-capabilities-error');
    expect(alert).toHaveTextContent("You don't have permission to perform this action.");
    expect(screen.queryAllByRole('button')).toHaveLength(0);
  });

  it('404: the connector is gone — the list is reloaded, nothing about it is shown', async () => {
    vi.mocked(readApi.getConnectorCapabilities).mockRejectedValue(new ApiError('x', 404));
    const { onRefresh } = renderRows([connector()]);
    const alert = await screen.findByTestId('generic-capabilities-error');
    expect(alert).toHaveTextContent(/no longer available/i);
    expect(alert.textContent).not.toMatch(/organization|tenant/i);
    expect(onRefresh).toHaveBeenCalledTimes(1);
    expect(screen.queryAllByRole('button')).toHaveLength(0);
  });

  it('409 unsupported source: explained, no Retry, no actions', async () => {
    vi.mocked(readApi.getConnectorCapabilities).mockRejectedValue(new ApiError('x', 409));
    renderRows([connector()]);
    const alert = await screen.findByTestId('generic-capabilities-error');
    expect(alert).toHaveTextContent(/not supported/i);
    expect(screen.queryAllByRole('button')).toHaveLength(0);
  });

  it('an answer about a different connector id is not trusted', async () => {
    vi.mocked(readApi.getConnectorCapabilities).mockResolvedValue({
      connector_id: BC_B, source_system: BC_SOURCE, connector_type: 'erp', capabilities: BC_CAPABILITIES,
    });
    renderRows([connector()]);
    await screen.findByTestId('generic-capabilities-error');
    expect(screen.queryByRole('button', { name: TEST_BTN })).not.toBeInTheDocument();
  });

  it('while loading, no operation is offered and the wait is announced', async () => {
    vi.mocked(readApi.getConnectorCapabilities).mockReturnValue(new Promise(() => {}) as never);
    renderRows([connector()]);
    expect(screen.getByTestId('generic-capabilities-loading')).toHaveAttribute('role', 'status');
    expect(screen.queryAllByRole('button')).toHaveLength(0);
  });
});

// ── Permissions ─────────────────────────────────────────────────────────────

describe('permission and capability are BOTH required', () => {
  it.each(['admin', 'executive', 'manager'])('%s (ConnectorOperate) gets the capability-backed actions', async role => {
    signedInAs(role);
    capabilitiesById({ [BC_A]: BC_CAPABILITIES });
    renderRows([connector()]);
    const row = await loaded();
    expect(row.getAllByRole('button')).toHaveLength(3);
  });

  it.each(['analyst', 'employee', null, 'ADMIN', 'super_admin'])(
    '%s: capability present, permission absent -> nothing rendered and nothing requested', async role => {
      signedInAs(role);
      capabilitiesById({ [BC_A]: BC_CAPABILITIES });
      const { container } = renderRows([connector()]);
      await act(async () => { await new Promise(r => setTimeout(r, 20)); });
      expect(container.querySelector('[data-testid^="generic-actions-"]')).toBeNull();
      expect(screen.queryAllByRole('button')).toHaveLength(0);
      expect(readApi.getConnectorCapabilities).not.toHaveBeenCalled();
    });
});

// ── Test Connection ─────────────────────────────────────────────────────────

describe('Test Connection', () => {
  beforeEach(() => capabilitiesById({ [BC_A]: BC_CAPABILITIES }));

  it('one click = one request, by connector id only, with no body argument', async () => {
    vi.mocked(executionApi.testConnectorConnection).mockResolvedValue(testResult(BC_A));
    renderRows([connector()]);
    const row = await loaded();
    await userEvent.click(row.getByRole('button', { name: TEST_BTN }));
    await screen.findByTestId('generic-feedback');
    expect(vi.mocked(executionApi.testConnectorConnection).mock.calls).toEqual([[BC_A]]);
    expect(screen.getByTestId('generic-feedback')).toHaveAttribute('data-intent', 'success');
  });

  it('a double activation while pending sends once, and the pending state is announced', async () => {
    const d = deferred<ConnectorTestConnectionResult>();
    vi.mocked(executionApi.testConnectorConnection).mockReturnValue(d.promise);
    renderRows([connector()]);
    const row = await loaded();
    const btn = row.getByRole('button', { name: TEST_BTN });
    await userEvent.dblClick(btn);
    await userEvent.click(btn);
    expect(executionApi.testConnectorConnection).toHaveBeenCalledTimes(1);
    expect(btn).toHaveAttribute('aria-busy', 'true');
    expect(btn).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByTestId('generic-operation-status')).toHaveTextContent('Testing connection…');
    // Every operation in the row is fenced while one runs.
    expect(row.getByRole('button', { name: SYNC_BTN })).toHaveAttribute('aria-disabled', 'true');
    await act(async () => { d.resolve(testResult(BC_A)); });
    expect(btn).not.toHaveAttribute('aria-disabled', 'true');
  });

  it('a failed test shows the safe backend message, keeps the connector, and does not retry', async () => {
    vi.mocked(executionApi.testConnectorConnection).mockResolvedValue(testResult(BC_A, { status: 'failed', message: 'Authentication was refused by the source.' }));
    const { onRefresh } = renderRows([connector()]);
    const row = await loaded();
    await userEvent.click(row.getByRole('button', { name: TEST_BTN }));
    const fb = await screen.findByTestId('generic-feedback');
    expect(fb).toHaveTextContent('Connection test failed.');
    expect(fb).toHaveTextContent('Authentication was refused by the source.');
    expect(fb).toHaveAttribute('role', 'alert');
    expect(executionApi.testConnectorConnection).toHaveBeenCalledTimes(1);
    expect(onRefresh).not.toHaveBeenCalled();
    // Explicit retry is the user's choice and remains available.
    expect(row.getByRole('button', { name: TEST_BTN })).not.toHaveAttribute('aria-disabled', 'true');
  });

  it.each([
    [500, /result is unknown/i],
    [403, /don't have permission/i],
    [409, /current state/i],
    [400, /was refused/i],
    [401, /sign in again/i],
  ])('HTTP %i is reported safely and never retried', async (status, text) => {
    vi.mocked(executionApi.testConnectorConnection).mockRejectedValue(new ApiError('x', status));
    renderRows([connector()]);
    const row = await loaded();
    await userEvent.click(row.getByRole('button', { name: TEST_BTN }));
    expect(await screen.findByTestId('generic-feedback')).toHaveTextContent(text);
    await act(async () => { await new Promise(r => setTimeout(r, 20)); });
    expect(executionApi.testConnectorConnection).toHaveBeenCalledTimes(1);
  });

  it('404 reloads the list and reports the connector as gone', async () => {
    vi.mocked(executionApi.testConnectorConnection).mockRejectedValue(new ApiError('x', 404));
    const { onRefresh } = renderRows([connector()]);
    const row = await loaded();
    await userEvent.click(row.getByRole('button', { name: TEST_BTN }));
    expect(await screen.findByTestId('generic-feedback')).toHaveTextContent(/no longer available/i);
    expect(onRefresh).toHaveBeenCalledTimes(1);
  });

  it('is operable from the keyboard and keeps focus after completion', async () => {
    vi.mocked(executionApi.testConnectorConnection).mockResolvedValue(testResult(BC_A));
    renderRows([connector()]);
    const row = await loaded();
    const btn = row.getByRole('button', { name: TEST_BTN });
    btn.focus();
    await userEvent.keyboard('{Enter}');
    await screen.findByTestId('generic-feedback');
    expect(executionApi.testConnectorConnection).toHaveBeenCalledTimes(1);
    expect(document.activeElement).toBe(row.getByRole('button', { name: TEST_BTN }));
  });
});

// ── Discovery ───────────────────────────────────────────────────────────────

describe('Discovery', () => {
  beforeEach(() => capabilitiesById({ [BC_A]: BC_CAPABILITIES }));

  it('one click = one connector-id request; nothing else runs', async () => {
    vi.mocked(executionApi.runConnectorDiscovery).mockResolvedValue(discoveryResult(BC_A, { event_type_coverage: { status: 'covered', missing_event_types: [] } }));
    renderRows([connector()]);
    const row = await loaded();
    await userEvent.click(row.getByRole('button', { name: DISCOVERY_BTN }));
    expect(await screen.findByTestId('generic-feedback')).toHaveTextContent('Discovery completed: 4 discovered, 3 recommended for sync.');
    expect(screen.getByTestId('generic-coverage-covered')).toBeInTheDocument();
    expect(vi.mocked(executionApi.runConnectorDiscovery).mock.calls).toEqual([[BC_A]]);
    expect(executionApi.testConnectorConnection).not.toHaveBeenCalled();
    expect(executionApi.syncConnectorNow).not.toHaveBeenCalled();
    expect(executionApi.backfillConnector).not.toHaveBeenCalled();
  });

  it('double activation sends once', async () => {
    const d = deferred<ConnectorDiscoveryResult>();
    vi.mocked(executionApi.runConnectorDiscovery).mockReturnValue(d.promise);
    renderRows([connector()]);
    const row = await loaded();
    await userEvent.dblClick(row.getByRole('button', { name: DISCOVERY_BTN }));
    expect(executionApi.runConnectorDiscovery).toHaveBeenCalledTimes(1);
    await act(async () => { d.resolve(discoveryResult(BC_A)); });
  });

  it('missing event types are REPORTED, never declared', async () => {
    vi.mocked(executionApi.runConnectorDiscovery).mockResolvedValue(discoveryResult(BC_A, {
      event_type_coverage: { status: 'incomplete', missing_event_types: ['bc.sales_invoice.posted', 'bc.vendor.updated'] },
    }));
    renderRows([connector()]);
    const row = await loaded();
    await userEvent.click(row.getByRole('button', { name: DISCOVERY_BTN }));
    const missing = await screen.findByTestId('generic-coverage-missing');
    expect(missing).toHaveTextContent('bc.sales_invoice.posted');
    expect(missing).toHaveTextContent('bc.vendor.updated');
    expect(declarationApi.replaceConnectorEventTypeDefinitions).not.toHaveBeenCalled();
    expect(declarationApi.readConnectorEventTypeDefinitions).not.toHaveBeenCalled();
    expect(screen.queryByRole('button', { name: /declare/i })).not.toBeInTheDocument();
  });

  it('a failed discovery is shown safely and not retried', async () => {
    vi.mocked(executionApi.runConnectorDiscovery).mockResolvedValue(discoveryResult(BC_A, { status: 'failed', message: 'The source refused metadata access.' }));
    renderRows([connector()]);
    const row = await loaded();
    await userEvent.click(row.getByRole('button', { name: DISCOVERY_BTN }));
    const fb = await screen.findByTestId('generic-feedback');
    expect(fb).toHaveTextContent('Discovery failed.');
    expect(fb).toHaveTextContent('The source refused metadata access.');
    expect(executionApi.runConnectorDiscovery).toHaveBeenCalledTimes(1);
  });

  it('undeterminable coverage is stated, not guessed', async () => {
    vi.mocked(executionApi.runConnectorDiscovery).mockResolvedValue(discoveryResult(BC_A, { event_type_coverage: { status: 'undeterminable', missing_event_types: [] } }));
    renderRows([connector()]);
    const row = await loaded();
    await userEvent.click(row.getByRole('button', { name: DISCOVERY_BTN }));
    expect(await screen.findByTestId('generic-coverage-unavailable')).toHaveTextContent('undeterminable');
  });
});

// ── Sync ────────────────────────────────────────────────────────────────────

describe('Sync', () => {
  beforeEach(() => capabilitiesById({ [BC_A]: BC_CAPABILITIES }));

  it('one click = one connector-id request through the ordinary manual sync client', async () => {
    vi.mocked(executionApi.syncConnectorNow).mockResolvedValue(syncResult(BC_A));
    const { onLatestSync, onRefresh } = renderRows([connector()]);
    const row = await loaded();
    await userEvent.click(row.getByRole('button', { name: SYNC_BTN }));
    expect(await screen.findByTestId('generic-feedback')).toHaveTextContent('Sync complete: 10 record(s) fetched, 7 published, 3 skipped.');
    // No body, no trigger: the server records an API-invoked sync as Manual.
    expect(vi.mocked(executionApi.syncConnectorNow).mock.calls).toEqual([[BC_A]]);
    expect(executionApi.backfillConnector).not.toHaveBeenCalled();
    expect(onLatestSync).toHaveBeenCalledWith('2026-10-05T10:00:05Z');
    // The page reload would unmount this row and erase the result; it is not triggered automatically.
    expect(onRefresh).not.toHaveBeenCalled();
  });

  it('double activation sends once', async () => {
    const d = deferred<ConnectorSyncExecutionResult>();
    vi.mocked(executionApi.syncConnectorNow).mockReturnValue(d.promise);
    renderRows([connector()]);
    const row = await loaded();
    await userEvent.dblClick(row.getByRole('button', { name: SYNC_BTN }));
    expect(executionApi.syncConnectorNow).toHaveBeenCalledTimes(1);
    expect(screen.getByTestId('generic-operation-status')).toHaveTextContent('Sync in progress…');
    await act(async () => { d.resolve(syncResult(BC_A)); });
  });

  it('a failed sync is shown safely, does not move Last Sync, and is never retried automatically', async () => {
    vi.mocked(executionApi.syncConnectorNow).mockResolvedValue(syncResult(BC_A, { status: 'failed', message: 'Sync refused: declaration incomplete.', records_fetched: 0, events_published: 0, duplicates_skipped: 0 }));
    const { onLatestSync } = renderRows([connector()]);
    const row = await loaded();
    await userEvent.click(row.getByRole('button', { name: SYNC_BTN }));
    const fb = await screen.findByTestId('generic-feedback');
    expect(fb).toHaveAttribute('data-intent', 'error');
    expect(fb).toHaveTextContent('Sync refused: declaration incomplete.');
    await act(async () => { await new Promise(r => setTimeout(r, 20)); });
    expect(executionApi.syncConnectorNow).toHaveBeenCalledTimes(1);
    expect(onLatestSync).not.toHaveBeenCalled();
  });

  it('a transport failure is reported as unknown and not retried', async () => {
    vi.mocked(executionApi.syncConnectorNow).mockRejectedValue(new TypeError('network down'));
    renderRows([connector()]);
    const row = await loaded();
    await userEvent.click(row.getByRole('button', { name: SYNC_BTN }));
    expect(await screen.findByTestId('generic-feedback')).toHaveTextContent(/result is unknown/i);
    await act(async () => { await new Promise(r => setTimeout(r, 20)); });
    expect(executionApi.syncConnectorNow).toHaveBeenCalledTimes(1);
  });
});

// ── Multi-instance ──────────────────────────────────────────────────────────

describe('two Business Central connectors in one tenant stay independent', () => {
  const a = connector({ connector_id: BC_A });
  const b = connector({ connector_id: BC_B });

  it('each row asks for and renders its own capabilities', async () => {
    capabilitiesById({ [BC_A]: ['test_connection'], [BC_B]: ['discovery', 'sync', 'test_connection'] });
    renderRows([a, b]);
    await waitFor(() => expect(screen.queryAllByTestId('generic-capabilities-loading')).toHaveLength(0));
    expect(rowOf(BC_A).getAllByRole('button')).toHaveLength(1);
    expect(rowOf(BC_B).getAllByRole('button')).toHaveLength(3);
    expect(vi.mocked(readApi.getConnectorCapabilities).mock.calls.map(c => c[0]).sort()).toEqual([BC_A, BC_B].sort());
  });

  it('Test, Discovery and Sync each target the clicked connector id, and busy/result state does not leak', async () => {
    capabilitiesById({ [BC_A]: BC_CAPABILITIES, [BC_B]: BC_CAPABILITIES });
    const dTest = deferred<ConnectorTestConnectionResult>();
    vi.mocked(executionApi.testConnectorConnection).mockReturnValue(dTest.promise);
    vi.mocked(executionApi.runConnectorDiscovery).mockImplementation(async id => discoveryResult(id));
    vi.mocked(executionApi.syncConnectorNow).mockImplementation(async id => syncResult(id, { status: 'failed', message: 'B failed' }));
    renderRows([a, b]);
    await waitFor(() => expect(screen.queryAllByTestId('generic-capabilities-loading')).toHaveLength(0));

    // A is testing; B is untouched and fully usable.
    await userEvent.click(rowOf(BC_A).getByRole('button', { name: TEST_BTN }));
    expect(vi.mocked(executionApi.testConnectorConnection).mock.calls).toEqual([[BC_A]]);
    expect(rowOf(BC_A).getByRole('button', { name: SYNC_BTN })).toHaveAttribute('aria-disabled', 'true');
    expect(rowOf(BC_B).getByRole('button', { name: SYNC_BTN })).not.toHaveAttribute('aria-disabled', 'true');

    await userEvent.click(rowOf(BC_B).getByRole('button', { name: DISCOVERY_BTN }));
    await waitFor(() => expect(rowOf(BC_B).getByTestId('generic-feedback')).toHaveTextContent('Discovery completed'));
    expect(vi.mocked(executionApi.runConnectorDiscovery).mock.calls).toEqual([[BC_B]]);

    await userEvent.click(rowOf(BC_B).getByRole('button', { name: SYNC_BTN }));
    await waitFor(() => expect(rowOf(BC_B).getByTestId('generic-feedback')).toHaveTextContent('B failed'));
    expect(vi.mocked(executionApi.syncConnectorNow).mock.calls).toEqual([[BC_B]]);

    // B's failure never appears on A, and A is still pending its own test.
    expect(rowOf(BC_A).queryByTestId('generic-feedback')).not.toBeInTheDocument();
    expect(rowOf(BC_A).getByTestId('generic-operation-status')).toHaveTextContent('Testing connection…');
    await act(async () => { dTest.resolve(testResult(BC_A)); });
    expect(rowOf(BC_A).getByTestId('generic-feedback')).toHaveTextContent('Connection test succeeded.');
    expect(rowOf(BC_B).getByTestId('generic-feedback')).toHaveTextContent('B failed');
  });

  it('one row failing to load capabilities does not affect the other', async () => {
    vi.mocked(readApi.getConnectorCapabilities).mockImplementation(async id => {
      if (id === BC_A) throw new ApiError('x', 500);
      return { connector_id: id, source_system: BC_SOURCE, connector_type: 'erp', capabilities: BC_CAPABILITIES };
    });
    renderRows([a, b]);
    await waitFor(() => expect(rowOf(BC_A).getByTestId('generic-capabilities-error')).toBeInTheDocument());
    expect(rowOf(BC_A).queryByRole('button', { name: TEST_BTN })).not.toBeInTheDocument();
    await waitFor(() => expect(rowOf(BC_B).getAllByRole('button')).toHaveLength(3));
  });
});

// ── Privacy ─────────────────────────────────────────────────────────────────

describe('privacy', () => {
  it('renders no credential, configuration or vendor payload, and no capability identifiers as raw text', async () => {
    capabilitiesById({ [BC_A]: BC_CAPABILITIES });
    vi.mocked(executionApi.testConnectorConnection).mockResolvedValue(testResult(BC_A));
    const { container } = renderRows([connector()]);
    const row = await loaded();
    await userEvent.click(row.getByRole('button', { name: TEST_BTN }));
    await screen.findByTestId('generic-feedback');
    expect(container.innerHTML).not.toMatch(/credential_ref|vault:|secret|client_secret|token|fence_generation|organization_id/i);
    expect(container.textContent).not.toContain('test_connection');
  });
});

// ── Permanent source guards ─────────────────────────────────────────────────

describe('source guards', () => {
  const code = (file: string) => readFileSync(resolve(process.cwd(), file), 'utf8')
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .replace(/(^|[^:])\/\/.*$/gm, '$1');
  const GENERIC = 'src/components/GenericConnectorActionRow.tsx';

  it('the generic row names no source system and reads no source/transport/registration field', () => {
    const text = code(GENERIC);
    expect(text).not.toMatch(/dynamics|business.?central|odoo|\bbc\b/i);
    expect(text).not.toMatch(/source_system|connector_type|transport_mode|backfill_supported|incremental_sync_supported|polling_interval/);
    expect(text).not.toMatch(/switch\s*\(/);
  });

  it('the generic row offers no Backfill, Polling or scheduler control', () => {
    const text = code(GENERIC);
    expect(text).not.toMatch(/backfillConnector|\/backfill|'backfill'|'polling'|schedul/i);
  });

  it('no dynamic import, eval or string-built component anywhere on the action path', () => {
    for (const file of [GENERIC, 'src/connectors/adapterRegistry.ts', 'src/connectors/connectorAdapters.ts', 'src/pages/ConnectorsPage.tsx']) {
      expect(code(file), file).not.toMatch(/import\(|eval\(|new Function|React\.lazy|lazy\(/);
    }
  });

  it('the generic row never touches declarations, configuration, credentials or fences', () => {
    const text = code(GENERIC);
    expect(text).not.toMatch(/connectorDeclarationApi|replaceConnectorEventTypeDefinitions|mergeAdditiveDeclaration|resolveMissingEventTypes/);
    expect(text).not.toMatch(/connectorConfigurationApi|fetchConfiguration|credential_ref|vault|secret|fence_generation|fenceGeneration/i);
    expect(text).not.toMatch(/organization/i);
    expect(text).not.toMatch(/localStorage|sessionStorage/);
  });

  it('each operation is issued from exactly one call site — no retry loop', () => {
    const text = code(GENERIC);
    for (const fn of ['testConnectorConnection(', 'runConnectorDiscovery(', 'syncConnectorNow(', 'getConnectorCapabilities(']) {
      expect(text.split(fn).length - 1, fn).toBe(1);
    }
    expect(text).not.toMatch(/setInterval|retryCount|attempts?\s*[<+]/);
  });

  it('every operation is gated on an exact capability identifier from the response', () => {
    const text = code(GENERIC);
    expect(text).toMatch(/CAP_TEST = 'test_connection'/);
    expect(text).toMatch(/CAP_DISCOVERY = 'discovery'/);
    expect(text).toMatch(/CAP_SYNC = 'sync'/);
    expect(text).toMatch(/caps\.kind === 'loaded' \? caps\.capabilities : \[\]/);
  });

  it('the page keys rows by connector_id, never branches on source_system, and wires the generic fallback', () => {
    const text = code('src/pages/ConnectorsPage.tsx');
    expect(text).toMatch(/key=\{c\.connector_id\}/);
    expect(text).not.toMatch(/key=\{c\.source_system\}/);
    expect(text).not.toMatch(/source_system\s*===|===\s*['"]odoo|dynamics365_business_central/);
    expect(text).toMatch(/resolveActionRow\(CONNECTOR_ADAPTERS, c\.source_system, GenericConnectorActionRow\)/);
  });

  it('the AF-3 Add workflow does not use the generic row or gain Sync', () => {
    for (const file of ['src/components/ConnectorVerificationDialog.tsx', 'src/components/AddConnectorDialog.tsx']) {
      const text = code(file);
      expect(text, file).not.toMatch(/GenericConnectorActionRow|getConnectorCapabilities|syncConnectorNow|backfillConnector/);
    }
  });
});

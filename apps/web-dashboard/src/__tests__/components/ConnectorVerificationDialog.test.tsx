import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { render, screen, waitFor, within, act, configure } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ConnectorVerificationDialog, type VerificationSummary } from '@/components/ConnectorVerificationDialog';
import * as configApi from '@/services/connectorConfigurationApi';
import * as executionApi from '@/services/connectorExecutionApi';
import * as declarationApi from '@/services/connectorDeclarationApi';
import { ApiError } from '@/auth/apiClient';
import type { ConfigurationResponse } from '@/types/connectorConfiguration';
import type { ConnectorDiscoveryResult, ConnectorTestConnectionResult } from '@/types/connectorExecution';
import type { ConnectorType, ConnectorTypeEventDefinition } from '@/types/connectorType';
import { businessCentralLikeType, odooLikeType } from '../fixtures/connectorCatalog';

/**
 * AF-3 — VERIFY → optional DISCOVERY → explicit, additive DECLARATION REPAIR.
 *
 * One activation = one request, nothing chained or retried; the server's `configuration_verified` decides verification;
 * operations carry only the connector id; missing types resolve to the catalog's own definitions or fail closed; the
 * repair preserves the current declaration and adds only what Discovery reported; nothing syncs or backfills.
 */

vi.mock('@/services/connectorConfigurationApi', async () => {
  const actual = await vi.importActual<typeof configApi>('@/services/connectorConfigurationApi');
  return { ...actual, fetchConfiguration: vi.fn(), fetchConfigurationSchema: vi.fn(), saveConfiguration: vi.fn() };
});
vi.mock('@/services/connectorExecutionApi', () => ({
  testConnectorConnection: vi.fn(), runConnectorDiscovery: vi.fn(), syncConnectorNow: vi.fn(), backfillConnector: vi.fn(),
}));
vi.mock('@/services/connectorDeclarationApi', async () => {
  const actual = await vi.importActual<typeof declarationApi>('@/services/connectorDeclarationApi');
  return { ...actual, readConnectorEventTypeDefinitions: vi.fn(), replaceConnectorEventTypeDefinitions: vi.fn() };
});

configure({ asyncUtilTimeout: 5000 });
vi.setConfig({ testTimeout: 30_000 });

const ID = 'aaaaaaaa-0000-4000-8000-0000000000a1';
const test = vi.mocked(executionApi.testConnectorConnection);
const discover = vi.mocked(executionApi.runConnectorDiscovery);
const readDecl = vi.mocked(declarationApi.readConnectorEventTypeDefinitions);
const replaceDecl = vi.mocked(declarationApi.replaceConnectorEventTypeDefinitions);
const fetchConfig = vi.mocked(configApi.fetchConfiguration);

function configuration(verified: boolean, overrides: Partial<ConfigurationResponse> = {}): ConfigurationResponse {
  return {
    connector_id: ID, source_system: 'odoo', provider_schema_version: 1, configuration_schema_version: 1,
    configuration_revision: 2, verified_configuration_revision: verified ? 2 : null, configuration_verified: verified,
    adoption_state: verified ? 'generic_active' : 'generic_initial_unverified', recovery_required: false, values: {},
    secrets_status: 'available', secrets: [{ key: 'api_key', configured: true }], ...overrides,
  } as ConfigurationResponse;
}

const unverified = () => ({ configuration: configuration(false), etag: '"cfg-1:2"' });
const verifiedState = () => ({ configuration: configuration(true), etag: '"cfg-1:2"' });

function testResult(status: string, overrides: Partial<ConnectorTestConnectionResult> = {}): ConnectorTestConnectionResult {
  return {
    connector_id: ID, source_system: 'odoo', operation: 'test_connection', status, started_at: '', completed_at: '',
    message: null, warnings: [], source_version: null, ...overrides,
  };
}

function discoveryResult(coverage: ConnectorDiscoveryResult['event_type_coverage'], status = 'succeeded'): ConnectorDiscoveryResult {
  return {
    connector_id: ID, source_system: 'odoo', operation: 'discovery', status, started_at: '', completed_at: '',
    message: null, warnings: [], entities: [], entities_discovered: 7, entities_recommended_for_sync: 3,
    source_version: null, event_type_coverage: coverage,
  };
}

let onFinish: ReturnType<typeof vi.fn>;
let onEdit: ReturnType<typeof vi.fn>;
let onGone: ReturnType<typeof vi.fn>;
let onChanged: ReturnType<typeof vi.fn>;

function renderVerify(type: ConnectorType = odooLikeType()) {
  render(
    <FluentProvider theme={webLightTheme}>
      <ConnectorVerificationDialog
        connectorId={ID} connectorType={type} open onFinish={onFinish} onEditConfiguration={onEdit} onGone={onGone}
        onConnectorsChanged={onChanged}
      />
    </FluentProvider>,
  );
  return type;
}

async function ready() {
  await waitFor(() => expect(screen.queryByTestId('verify-loading')).not.toBeInTheDocument());
}

/** Verifies through the UI: test succeeds and the server reports the configuration verified. */
async function verifyThroughUi(user: ReturnType<typeof userEvent.setup>) {
  test.mockResolvedValue(testResult('succeeded'));
  fetchConfig.mockResolvedValue(verifiedState());
  await user.click(screen.getByTestId('verify-test-connection'));
  await screen.findByTestId('discovery-section');
}

beforeEach(() => {
  onFinish = vi.fn(); onEdit = vi.fn(); onGone = vi.fn(); onChanged = vi.fn();
  for (const m of [test, discover, readDecl, replaceDecl, fetchConfig, vi.mocked(executionApi.syncConnectorNow), vi.mocked(executionApi.backfillConnector)]) m.mockReset();
  fetchConfig.mockResolvedValue(unverified());
});
afterEach(() => {
  // Nothing in AF-3 may ever sync or backfill.
  expect(executionApi.syncConnectorNow).not.toHaveBeenCalled();
  expect(executionApi.backfillConnector).not.toHaveBeenCalled();
  vi.restoreAllMocks();
});

describe('AF-3 VERIFY — Test Connection is explicit and server-verified', () => {
  it('opens reading the current state; nothing runs automatically; Discovery is not offered before verification', async () => {
    renderVerify();
    await ready();
    expect(fetchConfig).toHaveBeenCalledWith(ID);
    expect(screen.getByTestId('verify-status')).toHaveTextContent('Configured, not yet tested.');
    expect(document.getElementById('verify-heading')).toHaveTextContent('Connection');
    await act(async () => { await new Promise(r => setTimeout(r, 50)); });
    expect(test).not.toHaveBeenCalled();
    expect(discover).not.toHaveBeenCalled();
    expect(screen.queryByTestId('discovery-section')).not.toBeInTheDocument();
    expect(screen.queryByTestId('discovery-run')).not.toBeInTheDocument();
  });

  it('one activation → one request by connector_id with no body; double click and Enter while pending stay one', async () => {
    test.mockReturnValue(new Promise(() => undefined));
    const user = userEvent.setup();
    renderVerify();
    await ready();
    await user.dblClick(screen.getByTestId('verify-test-connection'));
    screen.getByTestId('verify-test-connection').focus();
    await user.keyboard('{Enter}');
    expect(test).toHaveBeenCalledTimes(1);
    expect(test.mock.calls[0]).toEqual([ID]);
    expect(screen.getByTestId('verify-testing')).toHaveAttribute('role', 'status');
    // Pending actions are refused but stay FOCUSABLE (aria-disabled), so the activating control keeps keyboard focus
    // inside the dialog (AF-5 real-browser finding: a natively disabled button dropped focus out of the modal). The focus
    // itself is proven in Chromium (browser/add-connector-workflow.pw.ts); jsdom focus is not reliable under load.
    for (const id of ['verify-test-connection', 'verify-finish', 'verify-edit-configuration']) {
      expect(screen.getByTestId(id)).toHaveAttribute('aria-disabled', 'true');
      expect(screen.getByTestId(id)).not.toHaveAttribute('disabled');
    }
  });

  it('success that the SERVER confirms → "Connection verified." and Discovery offered, not run', async () => {
    const user = userEvent.setup();
    renderVerify();
    await ready();
    await verifyThroughUi(user);
    expect(screen.getByTestId('verify-test-result')).toHaveTextContent('Connection verified.');
    expect(screen.getByTestId('verify-status')).toHaveTextContent('Connection verified.');
    expect(fetchConfig).toHaveBeenCalledTimes(2);
    expect(onChanged).toHaveBeenCalledTimes(1);
    expect(screen.getByTestId('discovery-run')).toHaveTextContent('Run Discovery');
    expect(discover).not.toHaveBeenCalled();
  });

  it('HTTP success with status succeeded but the server NOT verified → not verified, no Discovery', async () => {
    test.mockResolvedValue(testResult('succeeded'));
    fetchConfig.mockResolvedValue(unverified());
    const user = userEvent.setup();
    renderVerify();
    await ready();
    await user.click(screen.getByTestId('verify-test-connection'));
    expect(await screen.findByTestId('verify-test-result')).toHaveTextContent('the current configuration is not verified');
    expect(screen.getByTestId('verify-status')).toHaveTextContent('Connection not verified.');
    expect(screen.queryByTestId('discovery-section')).not.toBeInTheDocument();
  });

  it('a failed test keeps everything, shows the server message, and offers explicit Retry and Edit configuration', async () => {
    test.mockResolvedValue(testResult('failed', { message: 'Authentication was rejected by the source.' }));
    const user = userEvent.setup();
    renderVerify();
    await ready();
    await user.click(screen.getByTestId('verify-test-connection'));
    const alert = await screen.findByTestId('verify-test-result');
    expect(alert).toHaveAttribute('role', 'alert');
    expect(alert).toHaveTextContent('Connection test failed.');
    expect(alert).toHaveTextContent('Authentication was rejected by the source.');
    expect(screen.getByTestId('verify-test-connection')).toHaveTextContent('Retry Test Connection');
    expect(screen.queryByTestId('discovery-section')).not.toBeInTheDocument();
    expect(test).toHaveBeenCalledTimes(1);
    await user.click(screen.getByTestId('verify-test-connection'));
    expect(test).toHaveBeenCalledTimes(2);
    await waitFor(() => expect(screen.getByTestId('verify-edit-configuration')).toBeEnabled());
    await user.click(screen.getByTestId('verify-edit-configuration'));
    expect(onEdit).toHaveBeenCalledTimes(1);
    expect(replaceDecl).not.toHaveBeenCalled();
  });

  it('a network failure is an unknown result: reloaded, never retried', async () => {
    test.mockRejectedValue(new TypeError('Failed to fetch'));
    const user = userEvent.setup();
    renderVerify();
    await ready();
    await user.click(screen.getByTestId('verify-test-connection'));
    expect(await screen.findByTestId('verify-test-result')).toHaveTextContent('result is unknown');
    await act(async () => { await new Promise(r => setTimeout(r, 50)); });
    expect(test).toHaveBeenCalledTimes(1);
    expect(fetchConfig).toHaveBeenCalledTimes(2);
  });

  it('403 shows the not-permitted message; 404 ends the flow', async () => {
    test.mockRejectedValueOnce(new ApiError('Forbidden', 403)).mockRejectedValueOnce(new ApiError('Not found', 404));
    const user = userEvent.setup();
    renderVerify();
    await ready();
    await user.click(screen.getByTestId('verify-test-connection'));
    expect(await screen.findByTestId('verify-test-result')).toHaveTextContent("You don't have permission to perform this action.");
    await user.click(screen.getByTestId('verify-test-connection'));
    await waitFor(() => expect(onGone).toHaveBeenCalledTimes(1));
  });

  it('a non-testable server state (recovery) disables Test Connection and explains why', async () => {
    fetchConfig.mockResolvedValue({ configuration: configuration(false, { recovery_required: true }), etag: '"x"' });
    renderVerify();
    await ready();
    expect(screen.getByTestId('verify-test-connection')).toBeDisabled();
    expect(screen.getByTestId('verify-not-testable')).toBeInTheDocument();
  });

  it('operations follow the type capabilities: no Test Connection / Discovery when the catalog entry does not offer them', async () => {
    renderVerify({ ...odooLikeType(), capabilities: ['sync'] });
    await ready();
    expect(screen.queryByTestId('verify-test-connection')).not.toBeInTheDocument();
    expect(screen.getByTestId('verify-unsupported')).toBeInTheDocument();
  });

  it('an already-verified connector without the discovery capability is offered no Discovery', async () => {
    fetchConfig.mockResolvedValue(verifiedState());
    renderVerify({ ...odooLikeType(), capabilities: ['test_connection'] });
    await ready();
    expect(screen.getByTestId('verify-status')).toHaveTextContent('Connection verified.');
    expect(screen.queryByTestId('discovery-run')).not.toBeInTheDocument();
  });
});

describe('AF-3 DISCOVERY — optional, explicit, one request', () => {
  it('one click → one request by connector_id; double click stays one; covered → no declaration change', async () => {
    let resolveDiscovery: (r: ConnectorDiscoveryResult) => void = () => undefined;
    discover.mockReturnValue(new Promise(r => { resolveDiscovery = r; }));
    const user = userEvent.setup();
    renderVerify();
    await ready();
    await verifyThroughUi(user);
    await user.dblClick(screen.getByTestId('discovery-run'));
    expect(discover).toHaveBeenCalledTimes(1);
    expect(discover.mock.calls[0]).toEqual([ID]);
    expect(screen.getByTestId('discovery-running')).toHaveAttribute('role', 'status');
    await act(async () => { resolveDiscovery(discoveryResult({ status: 'covered', missing_event_types: [] })); });
    expect(await screen.findByTestId('coverage-covered')).toHaveTextContent('cover the next run');
    expect(screen.getByTestId('discovery-result')).toHaveTextContent('Discovery completed: 7 discovered, 3 recommended for sync.');
    expect(screen.queryByTestId('declare-missing')).not.toBeInTheDocument();
    expect(readDecl).not.toHaveBeenCalled();
    expect(replaceDecl).not.toHaveBeenCalled();
  });

  it('a discovery failure / network error is shown and never retried', async () => {
    discover.mockRejectedValueOnce(new TypeError('Failed to fetch'));
    const user = userEvent.setup();
    renderVerify();
    await ready();
    await verifyThroughUi(user);
    await user.click(screen.getByTestId('discovery-run'));
    expect(await screen.findByTestId('discovery-result')).toHaveTextContent('result is unknown');
    await act(async () => { await new Promise(r => setTimeout(r, 50)); });
    expect(discover).toHaveBeenCalledTimes(1);
  });

  it('undeterminable coverage is reported, with no repair offered', async () => {
    discover.mockResolvedValue(discoveryResult({ status: 'undeterminable', missing_event_types: [] }));
    const user = userEvent.setup();
    renderVerify();
    await ready();
    await verifyThroughUi(user);
    await user.click(screen.getByTestId('discovery-run'));
    expect(await screen.findByTestId('coverage-unavailable')).toHaveTextContent('undeterminable');
    expect(screen.queryByTestId('declare-missing')).not.toBeInTheDocument();
  });
});

describe('AF-3 DECLARATION — explicit, additive, catalog-driven', () => {
  const current = (): ConnectorTypeEventDefinition[] => {
    const t = odooLikeType();
    // What the server holds now: the initial three plus one the operator declared later.
    return [...t.initial_event_type_definitions, t.declarable_event_types[5]];
  };

  it('missing types are listed and NOT declared until the user asks; then current ∪ missing catalog objects, once', async () => {
    const type = renderVerify();
    discover.mockResolvedValue(discoveryResult({ status: 'incomplete', missing_event_types: ['customer_snapshot', 'product_snapshot'] }));
    const held = current();
    readDecl.mockResolvedValue(held);
    replaceDecl.mockResolvedValue(undefined);
    const user = userEvent.setup();
    await ready();
    await verifyThroughUi(user);
    await user.click(screen.getByTestId('discovery-run'));

    const list = await screen.findByTestId('missing-event-types');
    expect(list).toHaveAttribute('aria-labelledby', 'missing-heading');
    expect(within(list).getAllByRole('listitem', { hidden: true }).map(li => li.textContent)).toEqual(['customer_snapshot', 'product_snapshot']);
    await act(async () => { await new Promise(r => setTimeout(r, 50)); });
    expect(readDecl).not.toHaveBeenCalled();
    expect(replaceDecl).not.toHaveBeenCalled();

    await user.dblClick(screen.getByTestId('declare-missing'));
    await screen.findByTestId('declaration-result');
    expect(readDecl).toHaveBeenCalledTimes(1);
    expect(readDecl).toHaveBeenCalledWith(ID);
    expect(replaceDecl).toHaveBeenCalledTimes(1);
    const [targetId, sent] = replaceDecl.mock.calls[0];
    expect(targetId).toBe(ID);
    expect(sent.map(d => d.event_type)).toEqual([
      'sale_order_cancelled', 'sale_order_confirmed', 'sale_order_created', 'opportunity_lost', 'customer_snapshot', 'product_snapshot',
    ]);
    held.forEach((d, i) => expect(sent[i]).toBe(d));
    expect(sent[4]).toBe(type.declarable_event_types[0]);
    expect(sent[5]).toBe(type.declarable_event_types[1]);
    expect(screen.getByTestId('declaration-result')).toHaveTextContent('Declarations updated. Added:customer_snapshotproduct_snapshot');
    expect(screen.queryByTestId('declare-missing')).not.toBeInTheDocument();
    expect(screen.getByTestId('discovery-run')).toHaveTextContent('Run Discovery again');
    expect(discover).toHaveBeenCalledTimes(1);

    await user.click(screen.getByTestId('verify-finish'));
    expect(onFinish).toHaveBeenCalledWith<[VerificationSummary]>({
      verified: true, discoveryCompleted: true, undeclaredMissing: false, declarationsAdded: ['customer_snapshot', 'product_snapshot'],
    });
  });

  it('an unknown missing type fails CLOSED: no repair offered, nothing read or written', async () => {
    discover.mockResolvedValue(discoveryResult({ status: 'incomplete', missing_event_types: ['customer_snapshot', 'not_in_the_catalog'] }));
    const user = userEvent.setup();
    renderVerify();
    await ready();
    await verifyThroughUi(user);
    await user.click(screen.getByTestId('discovery-run'));
    const alert = await screen.findByTestId('coverage-unknown-types');
    expect(alert).toHaveAttribute('role', 'alert');
    expect(alert).toHaveTextContent('not_in_the_catalog');
    expect(screen.queryByTestId('declare-missing')).not.toBeInTheDocument();
    expect(readDecl).not.toHaveBeenCalled();
    expect(replaceDecl).not.toHaveBeenCalled();
    await user.click(screen.getByTestId('verify-finish'));
    expect(onFinish.mock.calls[0][0]).toMatchObject({ undeclaredMissing: true, declarationsAdded: [] });
  });

  it('an unknown update outcome is never re-sent; Declare is withdrawn until Discovery runs again', async () => {
    discover.mockResolvedValue(discoveryResult({ status: 'incomplete', missing_event_types: ['customer_snapshot'] }));
    readDecl.mockResolvedValue(current());
    replaceDecl.mockRejectedValue(new declarationApi.DeclarationUpdateOutcomeUnknownError());
    const user = userEvent.setup();
    renderVerify();
    await ready();
    await verifyThroughUi(user);
    await user.click(screen.getByTestId('discovery-run'));
    await user.click(await screen.findByTestId('declare-missing'));
    expect(await screen.findByTestId('declaration-result')).toHaveTextContent('could not confirm whether the declaration was updated');
    await act(async () => { await new Promise(r => setTimeout(r, 50)); });
    expect(replaceDecl).toHaveBeenCalledTimes(1);
    expect(screen.queryByTestId('declare-missing')).not.toBeInTheDocument();
    expect(onChanged).toHaveBeenCalled();
  });

  it('422 shows the server messages; 409 asks for Discovery again; neither is retried', async () => {
    discover.mockResolvedValue(discoveryResult({ status: 'incomplete', missing_event_types: ['customer_snapshot'] }));
    readDecl.mockResolvedValue(current());
    replaceDecl
      .mockRejectedValueOnce(new declarationApi.DeclarationUpdateRejectedError(422, [{ code: 'VALIDATION_ERROR', message: 'event_type_definitions contains 1 event type(s) the adapter does not permit.' }]))
      .mockRejectedValueOnce(new declarationApi.DeclarationUpdateRejectedError(409, [{ code: 'CONFLICT', message: 'raw-internal' }]));
    const user = userEvent.setup();
    renderVerify();
    await ready();
    await verifyThroughUi(user);
    await user.click(screen.getByTestId('discovery-run'));
    await user.click(await screen.findByTestId('declare-missing'));
    expect(await screen.findByTestId('declaration-result')).toHaveTextContent('does not permit');
    await user.click(screen.getByTestId('declare-missing'));
    await waitFor(() => expect(screen.getByTestId('declaration-result')).toHaveTextContent('Run Discovery again'));
    expect(screen.queryByText(/raw-internal/)).not.toBeInTheDocument();
    expect(replaceDecl).toHaveBeenCalledTimes(2);
  });

  it('Business Central: covered Discovery → no declaration update', async () => {
    discover.mockResolvedValue(discoveryResult({ status: 'covered', missing_event_types: [] }));
    const user = userEvent.setup();
    renderVerify(businessCentralLikeType());
    await ready();
    await verifyThroughUi(user);
    await user.click(screen.getByTestId('discovery-run'));
    await screen.findByTestId('coverage-covered');
    expect(replaceDecl).not.toHaveBeenCalled();
  });
});

describe('AF-3 — source guards', () => {
  const FILES = [
    'src/components/ConnectorVerificationDialog.tsx',
    'src/connectors/connectorDeclarationRepair.ts',
    'src/services/connectorDeclarationApi.ts',
  ];
  const code = (file: string) => readFileSync(resolve(process.cwd(), file), 'utf8')
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .replace(/(^|[^:])\/\/.*$/gm, '$1');

  it('no Sync / Backfill, no fence handling, no organization / credential / storage, no dynamic import', () => {
    for (const file of FILES) {
      const text = code(file);
      expect(text, file).not.toMatch(/syncConnectorNow|backfillConnector|\/sync\b|\/backfill|polling/i);
      expect(text, file).not.toMatch(/fence|generation/i);
      expect(text, file).not.toMatch(/organization|credential_ref|vault|localStorage|sessionStorage|import\(|eval\(/i);
      expect(text, file).not.toMatch(/<Input|<textarea|type="text"|JSON\.parse/);
    }
  });

  it('no adapter or event vocabulary in AF-3 source', () => {
    for (const file of FILES) {
      expect(code(file), file).not.toMatch(/['"]odoo['"]|dynamics365|Business Central|sale_order|sales_order|inventory_ledger|customer_snapshot/);
    }
  });

  it('operations take only the connector id; no configuration or secret is sent; nothing is chained or retried', () => {
    const dialog = code('src/components/ConnectorVerificationDialog.tsx');
    expect(dialog.match(/testConnectorConnection\(/g)).toHaveLength(1);
    expect(dialog).toMatch(/testConnectorConnection\(connectorId\)/);
    expect(dialog.match(/runConnectorDiscovery\(/g)).toHaveLength(1);
    expect(dialog).toMatch(/runConnectorDiscovery\(connectorId\)/);
    expect(dialog.match(/replaceConnectorEventTypeDefinitions\(/g)).toHaveLength(1);
    expect(dialog).not.toMatch(/saveConfiguration|secret|api_key|client_secret|setTimeout|setInterval|\bwhile\s*\(|\bfor\s*\(/);
    // Each operation is started only by its own button: Test never starts Discovery, Discovery never declares.
    expect(dialog.match(/void testConnection\(\)/g)).toHaveLength(1);
    expect(dialog.match(/void runDiscovery\(\)/g)).toHaveLength(1);
    expect(dialog.match(/void declareMissing\(\)/g)).toHaveLength(1);
    expect(dialog.match(/runDiscovery\(/g)).toHaveLength(2);
    expect(dialog.match(/declareMissing\(/g)).toHaveLength(2);
    const api = code('src/services/connectorDeclarationApi.ts');
    expect(api.match(/apiFetch\(/g)).toHaveLength(2);
    expect(api).toMatch(/JSON\.stringify\(\{ event_type_definitions: definitions \}\)/);
    expect(api).not.toMatch(/\bfor\s*\(|\bwhile\s*\(|setTimeout|retry/i);
  });

  it('never targets a connector by source_system', () => {
    for (const file of FILES) expect(code(file), file).not.toMatch(/source_system/);
  });
});

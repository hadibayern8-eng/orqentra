import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, waitFor, act, configure, fireEvent } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { AddConnectorDialog } from '@/components/AddConnectorDialog';
import { fetchConnectorTypes } from '@/services/connectorTypesApi';
import * as registrationApi from '@/services/connectorRegistrationApi';
import * as configApi from '@/services/connectorConfigurationApi';
import * as executionApi from '@/services/connectorExecutionApi';
import * as declarationApi from '@/services/connectorDeclarationApi';
import type { ConfigurationResponse, ConfigurationSchemaResponse } from '@/types/connectorConfiguration';
import type { ConnectorDiscoveryResult } from '@/types/connectorExecution';
import { createdConnector, odooLikeType } from '../fixtures/connectorCatalog';

/**
 * AF-3 through the whole Add flow: CONFIGURE save → VERIFY (nothing auto-run) → Edit configuration and back (the
 * server's state, not a remembered flag, decides verification) → Discovery → explicit declaration → truthful closing
 * notice. Two same-source connectors: every operation targets the returned connector_id of the active flow.
 */

vi.mock('@/services/connectorTypesApi', () => ({ fetchConnectorTypes: vi.fn() }));
vi.mock('@/services/connectorRegistrationApi', async () => {
  const actual = await vi.importActual<typeof registrationApi>('@/services/connectorRegistrationApi');
  return { ...actual, registerConnector: vi.fn() };
});
vi.mock('@/services/connectorConfigurationApi', async () => {
  const actual = await vi.importActual<typeof configApi>('@/services/connectorConfigurationApi');
  return { ...actual, fetchConfigurationSchema: vi.fn(), fetchConfiguration: vi.fn(), saveConfiguration: vi.fn() };
});
vi.mock('@/services/connectorExecutionApi', () => ({
  testConnectorConnection: vi.fn(), runConnectorDiscovery: vi.fn(), syncConnectorNow: vi.fn(), backfillConnector: vi.fn(),
}));
vi.mock('@/services/connectorDeclarationApi', async () => {
  const actual = await vi.importActual<typeof declarationApi>('@/services/connectorDeclarationApi');
  return { ...actual, readConnectorEventTypeDefinitions: vi.fn(), replaceConnectorEventTypeDefinitions: vi.fn() };
});

configure({ asyncUtilTimeout: 5000 });
vi.setConfig({ testTimeout: 40_000 });

const ID_A = 'aaaaaaaa-0000-4000-8000-0000000000aa';
const ID_B = 'bbbbbbbb-0000-4000-8000-0000000000bb';
const verified = new Set<string>();

function schema(id: string): ConfigurationSchemaResponse {
  return {
    connector_id: id, source_system: 'odoo', schema_version: 1, configuration_schema_version: 1,
    adoption_state: 'generic_initial_unverified',
    fields: [{ key: 'url', label: 'Instance URL', type: 'Uri', required: true, secret: false, group: 'Connection', order: 1 }],
  };
}
function configuration(id: string): ConfigurationResponse {
  const isVerified = verified.has(id);
  return {
    connector_id: id, source_system: 'odoo', provider_schema_version: 1, configuration_schema_version: 1,
    configuration_revision: 1, verified_configuration_revision: isVerified ? 1 : null, configuration_verified: isVerified,
    adoption_state: isVerified ? 'generic_active' : 'generic_initial_unverified', recovery_required: false, values: {},
    secrets_status: 'available', secrets: [],
  } as ConfigurationResponse;
}
function discovery(missing: string[]): ConnectorDiscoveryResult {
  return {
    connector_id: '', source_system: 'odoo', operation: 'discovery', status: 'succeeded', started_at: '', completed_at: '',
    message: null, warnings: [], entities: [], entities_discovered: 4, entities_recommended_for_sync: 2, source_version: null,
    event_type_coverage: missing.length ? { status: 'incomplete', missing_event_types: missing } : { status: 'covered', missing_event_types: [] },
  };
}

let onConnectorsChanged: ReturnType<typeof vi.fn>;
const dialogs = () => screen.queryAllByRole('dialog', { hidden: true });

beforeEach(() => {
  verified.clear();
  onConnectorsChanged = vi.fn();
  vi.mocked(fetchConnectorTypes).mockReset().mockResolvedValue([odooLikeType()]);
  vi.mocked(registrationApi.registerConnector).mockReset();
  vi.mocked(configApi.fetchConfigurationSchema).mockReset().mockImplementation(async id => schema(id));
  vi.mocked(configApi.fetchConfiguration).mockReset().mockImplementation(async id => ({ configuration: configuration(id), etag: '"cfg-1:1"' }));
  // A saved change makes the connector unverified again — the server's revision semantics.
  vi.mocked(configApi.saveConfiguration).mockReset().mockImplementation(async id => {
    verified.delete(id);
    return { configuration: configuration(id), etag: '"cfg-1:2"' };
  });
  vi.mocked(executionApi.testConnectorConnection).mockReset().mockImplementation(async id => {
    verified.add(id);
    return { connector_id: id, source_system: 'odoo', operation: 'test_connection', status: 'succeeded', started_at: '', completed_at: '', message: null, warnings: [], source_version: null };
  });
  vi.mocked(executionApi.runConnectorDiscovery).mockReset();
  vi.mocked(declarationApi.readConnectorEventTypeDefinitions).mockReset();
  vi.mocked(declarationApi.replaceConnectorEventTypeDefinitions).mockReset().mockResolvedValue(undefined);
  vi.mocked(executionApi.syncConnectorNow).mockReset();
  vi.mocked(executionApi.backfillConnector).mockReset();
});
afterEach(() => {
  expect(executionApi.syncConnectorNow).not.toHaveBeenCalled();
  expect(executionApi.backfillConnector).not.toHaveBeenCalled();
});

async function createAndSave(id: string, user = userEvent.setup()) {
  vi.mocked(registrationApi.registerConnector).mockResolvedValueOnce(createdConnector(id, 'odoo'));
  // { hidden: true }: after a dialog closes, Tabster may briefly leave the page aria-hidden in jsdom (see AF-1 notes).
  await user.click(screen.getByRole('button', { name: 'Add Connector', hidden: true }));
  await user.click(await screen.findByLabelText(/^Odoo/));
  await user.click(screen.getByTestId('add-connector-next'));
  await user.click(await screen.findByTestId('registration-create'));
  fireEvent.change(await screen.findByTestId('config-input-url'), { target: { value: 'https://source.example.test' } });
  await user.click(screen.getByTestId('config-save'));
  await screen.findByTestId('verify-section');
  await waitFor(() => expect(screen.queryByTestId('verify-loading')).not.toBeInTheDocument());
  return user;
}

function renderFlow() {
  render(<FluentProvider theme={webLightTheme}><AddConnectorDialog onConnectorsChanged={onConnectorsChanged} /></FluentProvider>);
}

describe('AF-3 in the Add flow', () => {
  it('configuration save → VERIFY as ONE dialog; no test, discovery or declaration happens by itself', async () => {
    renderFlow();
    await createAndSave(ID_A);
    await waitFor(() => expect(dialogs()).toHaveLength(1));
    expect(screen.getByTestId('verify-status')).toHaveTextContent('Configured, not yet tested.');
    await act(async () => { await new Promise(r => setTimeout(r, 50)); });
    expect(executionApi.testConnectorConnection).not.toHaveBeenCalled();
    expect(executionApi.runConnectorDiscovery).not.toHaveBeenCalled();
    expect(declarationApi.replaceConnectorEventTypeDefinitions).not.toHaveBeenCalled();
  });

  it('a configuration edit after verification brings back an UNVERIFIED state — no stale verified flag', async () => {
    renderFlow();
    const user = await createAndSave(ID_A);
    await user.click(screen.getByTestId('verify-test-connection'));
    await screen.findByTestId('discovery-section');

    await user.click(screen.getByTestId('verify-edit-configuration'));
    fireEvent.change(await screen.findByTestId('config-input-url'), { target: { value: 'https://changed.example.test' } });
    await user.click(screen.getByTestId('config-save'));
    await screen.findByTestId('verify-section');
    await waitFor(() => expect(screen.queryByTestId('verify-loading')).not.toBeInTheDocument());
    expect(screen.getByTestId('verify-status')).toHaveTextContent('Configured, not yet tested.');
    expect(screen.queryByTestId('discovery-section')).not.toBeInTheDocument();
    expect(vi.mocked(configApi.saveConfiguration).mock.calls.map(c => c[0])).toEqual([ID_A, ID_A]);
  });

  it('Edit configuration closed without saving returns to VERIFY', async () => {
    renderFlow();
    const user = await createAndSave(ID_A);
    await user.click(screen.getByTestId('verify-edit-configuration'));
    await screen.findByTestId('config-input-url');
    await user.keyboard('{Escape}');
    await screen.findByTestId('verify-section');
    expect(screen.queryByTestId('add-connector-notice')).not.toBeInTheDocument();
  });

  it('verify → discovery → explicit declaration → Finish: truthful notice, one of each request', async () => {
    const type = odooLikeType();
    vi.mocked(executionApi.runConnectorDiscovery).mockResolvedValue(discovery(['customer_snapshot']));
    vi.mocked(declarationApi.readConnectorEventTypeDefinitions).mockResolvedValue(type.initial_event_type_definitions);
    renderFlow();
    const user = await createAndSave(ID_A);
    await user.click(screen.getByTestId('verify-test-connection'));
    await user.click(await screen.findByTestId('discovery-run'));
    await user.click(await screen.findByTestId('declare-missing'));
    await screen.findByTestId('declaration-result');
    await user.click(screen.getByTestId('verify-finish'));
    await waitFor(() => expect(dialogs()).toHaveLength(0));
    const notice = screen.getByTestId('add-connector-notice');
    expect(notice).toHaveTextContent('Connection verified. Discovery completed. Declarations updated.');
    expect(notice).not.toHaveTextContent(/sync completed|fully operational|polling/i);
    expect(executionApi.testConnectorConnection).toHaveBeenCalledTimes(1);
    expect(executionApi.runConnectorDiscovery).toHaveBeenCalledTimes(1);
    expect(declarationApi.replaceConnectorEventTypeDefinitions).toHaveBeenCalledTimes(1);
    // Exactly the current declaration plus the ONE reported type — no other declarable type rides along.
    const sent = vi.mocked(declarationApi.replaceConnectorEventTypeDefinitions).mock.calls[0][1];
    expect(sent.map(d => d.event_type)).toEqual(['sale_order_cancelled', 'sale_order_confirmed', 'sale_order_created', 'customer_snapshot']);
  });

  it('closing VERIFY unverified leaves the connector, with honest copy and no rollback', async () => {
    renderFlow();
    const user = await createAndSave(ID_A);
    await user.click(screen.getByTestId('verify-finish'));
    await waitFor(() => expect(dialogs()).toHaveLength(0));
    expect(screen.getByTestId('add-connector-notice')).toHaveTextContent('The connector was created and configured. Its connection is not verified yet.');
    expect(registrationApi.registerConnector).toHaveBeenCalledTimes(1);
  });

  it('verified but Discovery skipped → "Discovery was not run."', async () => {
    renderFlow();
    const user = await createAndSave(ID_A);
    await user.click(screen.getByTestId('verify-test-connection'));
    await screen.findByTestId('discovery-section');
    await user.click(screen.getByTestId('verify-finish'));
    await waitFor(() => expect(dialogs()).toHaveLength(0));
    expect(screen.getByTestId('add-connector-notice')).toHaveTextContent('Connection verified. Discovery was not run.');
  });

  it('two same-source connectors: test, discovery and declaration of the second flow target only the second id', async () => {
    const type = odooLikeType();
    vi.mocked(executionApi.runConnectorDiscovery).mockResolvedValue(discovery(['product_snapshot']));
    vi.mocked(declarationApi.readConnectorEventTypeDefinitions).mockResolvedValue(type.initial_event_type_definitions);
    renderFlow();
    const user = await createAndSave(ID_A);
    await user.click(screen.getByTestId('verify-finish'));
    await waitFor(() => expect(dialogs()).toHaveLength(0));

    await createAndSave(ID_B, user);
    await user.click(screen.getByTestId('verify-test-connection'));
    await user.click(await screen.findByTestId('discovery-run'));
    await user.click(await screen.findByTestId('declare-missing'));
    await screen.findByTestId('declaration-result');
    expect(vi.mocked(executionApi.testConnectorConnection).mock.calls.map(c => c[0])).toEqual([ID_B]);
    expect(vi.mocked(executionApi.runConnectorDiscovery).mock.calls.map(c => c[0])).toEqual([ID_B]);
    expect(vi.mocked(declarationApi.readConnectorEventTypeDefinitions).mock.calls.map(c => c[0])).toEqual([ID_B]);
    expect(vi.mocked(declarationApi.replaceConnectorEventTypeDefinitions).mock.calls.map(c => c[0])).toEqual([ID_B]);
  });

  it('a 404 during verification ends the flow with a privacy-safe notice and refreshes the list', async () => {
    renderFlow();
    const user = await createAndSave(ID_A);
    const { ApiError } = await import('@/auth/apiClient');
    vi.mocked(executionApi.testConnectorConnection).mockRejectedValue(new ApiError('Not found', 404));
    onConnectorsChanged.mockClear();
    await user.click(screen.getByTestId('verify-test-connection'));
    await waitFor(() => expect(dialogs()).toHaveLength(0));
    expect(screen.getByTestId('add-connector-notice')).toHaveTextContent('This connector is no longer available.');
    expect(onConnectorsChanged).toHaveBeenCalled();
  });
});

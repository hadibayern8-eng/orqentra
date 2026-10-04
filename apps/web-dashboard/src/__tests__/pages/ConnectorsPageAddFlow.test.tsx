import { describe, it, expect, vi, beforeEach } from 'vitest';
import type { ReactNode } from 'react';
import { render, screen, waitFor, within, configure } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ConnectorsPage } from '@/pages/ConnectorsPage';
import { useConnectors } from '@/hooks/useConnectors';
import { fetchConnectorTypes } from '@/services/connectorTypesApi';
import * as registrationApi from '@/services/connectorRegistrationApi';
import * as configApi from '@/services/connectorConfigurationApi';
import * as executionApi from '@/services/connectorExecutionApi';
import type { ConfigurationResponse } from '@/types/connectorConfiguration';
import { createdConnector, foreignType } from '../fixtures/connectorCatalog';

/**
 * AF-2 at page level: Create refreshes the list through the page's ONE loader, the created connector is a normal row,
 * the configuration editor targets the RETURNED connector_id even beside a same-source connector, and recovery after a
 * remount is the row's ordinary Configure — nothing from the wizard survives in the browser.
 */

vi.mock('@/hooks/useConnectors', () => ({ useConnectors: vi.fn() }));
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
vi.mock('@/context/OrganizationContext', () => ({
  useOrganization: () => ({ organization: { id: 'org', name: 'Org', slug: 'org', timezone: 'UTC', region: 'eu' }, loading: false, error: null }),
  OrganizationProvider: ({ children }: { children: ReactNode }) => children,
}));
vi.mock('@/context/AuthContext', () => ({
  useAuth: () => ({
    status: 'authenticated',
    user: { userId: 'u', organizationId: 'org', role: 'admin', platformRole: null },
    signIn: vi.fn(), completeMfaChallenge: vi.fn(), signOut: vi.fn(), endSessionAfterSecurityChange: vi.fn(),
    signOutWarning: null, sessionNotice: null,
  }),
  AuthProvider: ({ children }: { children: ReactNode }) => children,
}));

configure({ asyncUtilTimeout: 5000 });
vi.setConfig({ testTimeout: 30_000 });

const EXISTING = 'eeeeeeee-0000-4000-8000-00000000000e';
const CREATED = 'cccccccc-0000-4000-8000-00000000000c';
const reload = vi.fn();

function configFor(id: string): ConfigurationResponse {
  return {
    connector_id: id, source_system: 'zeta_system', provider_schema_version: 1, configuration_schema_version: 1,
    configuration_revision: 0, verified_configuration_revision: null, configuration_verified: false,
    adoption_state: 'unconfigured', recovery_required: false, values: {}, secrets_status: 'available', secrets: [],
  } as unknown as ConfigurationResponse;
}

function renderPage() {
  return render(<FluentProvider theme={webLightTheme}><MemoryRouter><ConnectorsPage /></MemoryRouter></FluentProvider>);
}

function listWith(...ids: string[]) {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: ids.map(id => createdConnector(id, 'zeta_system')), loading: false, error: null, reload,
  });
}

beforeEach(() => {
  reload.mockReset();
  vi.mocked(fetchConnectorTypes).mockReset().mockResolvedValue([foreignType()]);
  vi.mocked(registrationApi.registerConnector).mockReset();
  vi.mocked(configApi.fetchConfigurationSchema).mockReset().mockImplementation(async id => ({
    connector_id: id, source_system: 'zeta_system', schema_version: 1, configuration_schema_version: 1,
    adoption_state: 'unconfigured', fields: [],
  }));
  vi.mocked(configApi.fetchConfiguration).mockReset().mockImplementation(async id => ({ configuration: configFor(id), etag: '"cfg-1:0"' }));
});

async function createThroughThePage(user = userEvent.setup()) {
  await user.click(screen.getByRole('button', { name: 'Add Connector' }));
  await user.click(await screen.findByLabelText(/Zeta Source/));
  await user.click(screen.getByTestId('add-connector-next'));
  await screen.findByTestId('registration-review');
  await user.click(within(screen.getByTestId('registration-auth-options')).getByLabelText('basic'));
  await user.click(within(screen.getByTestId('registration-transport-options')).getByLabelText('webhook'));
  await user.click(screen.getByTestId('registration-create'));
  return user;
}

describe('ConnectorsPage — AF-2 add flow', () => {
  it('Create refreshes through the page loader and configures exactly the returned connector, beside a same-source row', async () => {
    listWith(EXISTING);
    vi.mocked(registrationApi.registerConnector).mockResolvedValue(createdConnector(CREATED, 'zeta_system'));
    const view = renderPage();
    await createThroughThePage();

    await screen.findByTestId('config-intro');
    expect(reload).toHaveBeenCalledTimes(1);
    expect(vi.mocked(configApi.fetchConfiguration).mock.calls.map(c => c[0])).toEqual([CREATED]);

    // The loader returns the persisted list, now with both same-source connectors: two distinct rows by connector_id.
    listWith(EXISTING, CREATED);
    view.rerender(<FluentProvider theme={webLightTheme}><MemoryRouter><ConnectorsPage /></MemoryRouter></FluentProvider>);
    expect(screen.getByTestId(`connector-row-${EXISTING}`)).toBeInTheDocument();
    expect(screen.getByTestId(`connector-row-${CREATED}`)).toBeInTheDocument();
    expect(vi.mocked(configApi.fetchConfiguration).mock.calls.map(c => c[0])).toEqual([CREATED]);
    expect(executionApi.testConnectorConnection).not.toHaveBeenCalled();
    expect(executionApi.runConnectorDiscovery).not.toHaveBeenCalled();
    expect(executionApi.syncConnectorNow).not.toHaveBeenCalled();
    expect(executionApi.backfillConnector).not.toHaveBeenCalled();
  });

  it('an unknown outcome refreshes the list once and sends no second POST', async () => {
    listWith(EXISTING);
    vi.mocked(registrationApi.registerConnector).mockRejectedValue(new registrationApi.ConnectorRegistrationOutcomeUnknownError());
    renderPage();
    await createThroughThePage();
    await screen.findByTestId('registration-uncertain');
    expect(reload).toHaveBeenCalledTimes(1);
    expect(registrationApi.registerConnector).toHaveBeenCalledTimes(1);
  });

  it('after a remount, recovery is the persisted row and its ordinary Configure — no wizard state', async () => {
    listWith(EXISTING);
    vi.mocked(registrationApi.registerConnector).mockResolvedValue(createdConnector(CREATED, 'zeta_system'));
    const view = renderPage();
    await createThroughThePage();
    await screen.findByTestId('config-intro');
    view.unmount();

    listWith(EXISTING, CREATED);
    vi.mocked(configApi.fetchConfiguration).mockClear();
    renderPage();
    expect(screen.queryAllByRole('dialog', { hidden: true })).toHaveLength(0);
    const row = screen.getByTestId(`connector-row-${CREATED}`);
    await userEvent.setup().click(within(row).getByTestId('configure-connector'));
    await waitFor(() => expect(configApi.fetchConfiguration).toHaveBeenCalled());
    expect(vi.mocked(configApi.fetchConfiguration).mock.calls.map(c => c[0])).toEqual([CREATED]);
    expect(screen.queryByTestId('config-intro')).not.toBeInTheDocument();
    expect(registrationApi.registerConnector).toHaveBeenCalledTimes(1);
  });
});

import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { render, screen, waitFor, within, act, configure, fireEvent } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { AddConnectorDialog } from '@/components/AddConnectorDialog';
import { fetchConnectorTypes } from '@/services/connectorTypesApi';
import * as registrationApi from '@/services/connectorRegistrationApi';
import * as configApi from '@/services/connectorConfigurationApi';
import { ApiError } from '@/auth/apiClient';
import type { ConfigurationResponse, ConfigurationSchemaResponse } from '@/types/connectorConfiguration';
import {
  FORBIDDEN_REQUEST_FIELDS, businessCentralLikeType, createdConnector, foreignType, odooLikeType,
} from '../fixtures/connectorCatalog';

/**
 * AF-2 — Add Connector registration + configuration: TYPE → REVIEW → CREATE → CONFIGURE.
 *
 * The POST is built from the selected catalog entry only; Create is the first and only registration mutation, sent once
 * per activation and never retried; an unusable answer is reported as UNKNOWN with the list refreshed; after a 201 the
 * existing generic configuration editor opens — as a separate dialog — for the RETURNED connector_id.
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

configure({ asyncUtilTimeout: 5000 });
vi.setConfig({ testTimeout: 30_000 });

const registerConnector = vi.mocked(registrationApi.registerConnector);
const ID_A = 'aaaaaaaa-0000-4000-8000-00000000000a';
const ID_B = 'bbbbbbbb-0000-4000-8000-00000000000b';
const SECRET = 'plaintext-secret-value-123';

function schemaFor(connectorId: string): ConfigurationSchemaResponse {
  return {
    connector_id: connectorId, source_system: 'odoo', schema_version: 1, configuration_schema_version: 1,
    adoption_state: 'unconfigured',
    fields: [
      { key: 'url', label: 'Instance URL', type: 'Uri', required: true, secret: false, group: 'Connection', order: 10 },
      { key: 'api_key', label: 'API Key', type: 'String', required: true, secret: true, group: 'Connection', order: 20 },
    ],
  };
}

function configFor(connectorId: string, overrides: Partial<ConfigurationResponse> = {}): ConfigurationResponse {
  return {
    connector_id: connectorId, source_system: 'odoo', provider_schema_version: 1, configuration_schema_version: 1,
    configuration_revision: 0, verified_configuration_revision: null, configuration_verified: false,
    // A newly registered connector: nothing configured, nothing verified.
    adoption_state: 'unconfigured', recovery_required: false, values: {}, secrets_status: 'available',
    secrets: [{ key: 'api_key', configured: false }], ...overrides,
  } as ConfigurationResponse;
}

function arrangeConfiguration() {
  vi.mocked(configApi.fetchConfigurationSchema).mockImplementation(async id => schemaFor(id));
  vi.mocked(configApi.fetchConfiguration).mockImplementation(async id => ({ configuration: configFor(id), etag: `"cfg-1:0:${id}"` }));
  vi.mocked(configApi.saveConfiguration).mockImplementation(async id => ({
    configuration: configFor(id, {
      configuration_revision: 1, adoption_state: 'generic_initial_unverified', secrets: [{ key: 'api_key', configured: true }],
    }),
    etag: `"cfg-1:1:${id}"`,
  }));
}

let onConnectorsChanged: ReturnType<typeof vi.fn>;

function renderWorkflow() {
  return render(
    <FluentProvider theme={webLightTheme}><AddConnectorDialog onConnectorsChanged={onConnectorsChanged} /></FluentProvider>,
  );
}

/** Opens Add Connector, chooses the entry with the given display name and moves to the review. */
async function toReview(displayName: RegExp, user = userEvent.setup()) {
  await user.click(screen.getByRole('button', { name: 'Add Connector' }));
  await user.click(await screen.findByLabelText(displayName));
  await user.click(screen.getByTestId('add-connector-next'));
  await screen.findByTestId('registration-review');
  return user;
}

/**
 * Enters text into a field of the configuration editor with a change event. In this jsdom setup the focus manager
 * (Tabster) never activates a modal — user-event's patched focus() defeats its programmatic-focus detection — so ~100 ms
 * after any focus inside the editor it pulls focus to the first focusable element of the page (here: Add Connector),
 * truncating keyboard typing. The value semantics under test are unaffected; real-browser focus is the AF-5 closeout.
 */
async function typeInto(_user: ReturnType<typeof userEvent.setup>, element: HTMLElement, text: string) {
  fireEvent.change(element, { target: { value: text } });
  await waitFor(() => expect((element as HTMLInputElement).value).toBe(text));
}

const createButton = () => screen.getByTestId('registration-create');
const dialogs = () => screen.queryAllByRole('dialog', { hidden: true });

beforeEach(() => {
  onConnectorsChanged = vi.fn();
  vi.mocked(fetchConnectorTypes).mockReset();
  vi.mocked(fetchConnectorTypes).mockResolvedValue([odooLikeType(), businessCentralLikeType(), foreignType()]);
  registerConnector.mockReset();
  vi.mocked(configApi.fetchConfigurationSchema).mockReset();
  vi.mocked(configApi.fetchConfiguration).mockReset();
  vi.mocked(configApi.saveConfiguration).mockReset();
  arrangeConfiguration();
});
afterEach(() => { vi.restoreAllMocks(); });

describe('AF-2 — type step and review', () => {
  it('Next is disabled until a type is chosen; review and Back persist nothing', async () => {
    const user = userEvent.setup();
    renderWorkflow();
    await user.click(screen.getByRole('button', { name: 'Add Connector' }));
    await screen.findByTestId('connector-type-options');
    expect(screen.getByTestId('add-connector-next')).toBeDisabled();
    await user.click(screen.getByLabelText(/Zeta Source/));
    await user.click(screen.getByTestId('add-connector-next'));
    expect(await screen.findByTestId('registration-review')).toBeInTheDocument();
    await user.click(screen.getByTestId('registration-back'));
    expect(await screen.findByTestId('connector-type-options')).toBeInTheDocument();
    await user.click(screen.getByTestId('add-connector-close'));
    await waitFor(() => expect(dialogs()).toHaveLength(0));
    expect(registerConnector).not.toHaveBeenCalled();
    expect(configApi.saveConfiguration).not.toHaveBeenCalled();
    expect(onConnectorsChanged).not.toHaveBeenCalled();
  });

  it('presents a labelled review: heading, single offered auth / transport as platform-set facts, polling default', async () => {
    renderWorkflow();
    await toReview(/^Odoo/);
    const review = screen.getByTestId('registration-review');
    expect(review).toHaveAttribute('aria-labelledby', 'add-connector-review-heading');
    expect(document.getElementById('add-connector-review-heading')).toHaveTextContent('Registration review');
    expect(screen.getByTestId('registration-auth-fixed')).toHaveTextContent('api_key (set by the platform)');
    expect(screen.getByTestId('registration-transport-fixed')).toHaveTextContent('polling (set by the platform)');
    expect(screen.getByTestId('registration-polling-interval')).toHaveTextContent('300 seconds (platform default)');
    expect(screen.queryByTestId('registration-auth-options')).not.toBeInTheDocument();
    // No input the user could type a registration value into.
    expect(within(review).queryAllByRole('textbox', { hidden: true })).toHaveLength(0);
    expect(within(review).queryAllByRole('combobox', { hidden: true })).toHaveLength(0);
    expect(within(review).queryAllByRole('spinbutton', { hidden: true })).toHaveLength(0);
    expect(review.querySelectorAll('input[type="password"], input[type="text"], textarea, select')).toHaveLength(0);
    expect(within(review).queryByText(/organization|credential|vault|secret path/i)).not.toBeInTheDocument();
  });

  it('initial and required event types are checked, disabled and labelled as such; optional ones start unchecked', async () => {
    renderWorkflow();
    await toReview(/Zeta Source/);
    const group = screen.getByTestId('registration-event-types');
    expect(group.tagName).toBe('FIELDSET');
    expect(within(group).getByText('Event types').tagName).toBe('LEGEND');
    const box = (t: string) => screen.getByTestId(`registration-event-${t}`) as HTMLInputElement;
    expect(box('zz_alarm_raised')).toBeChecked();
    expect(box('zz_alarm_raised')).toBeDisabled();
    expect(screen.getByLabelText('zz_alarm_raised (required)')).toBe(box('zz_alarm_raised'));
    expect(box('zz_pulse_recorded')).toBeChecked();
    expect(box('zz_pulse_recorded')).toBeDisabled();
    expect(screen.getByLabelText('zz_pulse_recorded (included by default)')).toBe(box('zz_pulse_recorded'));
    expect(box('zz_extra_observed')).not.toBeChecked();
    expect(box('zz_extra_observed')).toBeEnabled();
  });

  it('several offered auth methods / transports require an explicit choice among the offered values only', async () => {
    const user = userEvent.setup();
    renderWorkflow();
    await toReview(/Zeta Source/, user);
    expect(createButton()).toBeDisabled();
    expect(screen.getByTestId('registration-problem')).toHaveAttribute('role', 'alert');
    const auth = screen.getByTestId('registration-auth-options');
    expect(auth).toHaveAttribute('aria-label', 'Authentication method');
    expect(within(auth).getAllByRole('radio', { hidden: true }).map(r => r.getAttribute('value'))).toEqual(['mtls', 'basic']);
    const transport = screen.getByTestId('registration-transport-options');
    expect(transport).toHaveAttribute('aria-label', 'Transport mode');
    expect(within(transport).getAllByRole('radio', { hidden: true }).map(r => r.getAttribute('value'))).toEqual(['webhook', 'polling']);

    // Nothing is pre-chosen when the catalog offers several values.
    expect(within(auth).getAllByRole('radio', { hidden: true }).filter(r => (r as HTMLInputElement).checked)).toHaveLength(0);
    expect(within(transport).getAllByRole('radio', { hidden: true }).filter(r => (r as HTMLInputElement).checked)).toHaveLength(0);
    // Transport alone is not enough: the auth method must be chosen explicitly too.
    await user.click(within(transport).getByLabelText('webhook'));
    expect(createButton()).toBeDisabled();
    await user.click(within(auth).getByLabelText('basic'));
    expect(createButton()).toBeEnabled();
    expect(screen.queryByTestId('registration-polling-interval')).not.toBeInTheDocument();
    await user.click(within(transport).getByLabelText('polling'));
    expect(screen.getByTestId('registration-polling-interval')).toHaveTextContent('917 seconds (platform default)');
  });

  it('a catalog entry offering no auth method is refused safely; Create stays disabled', async () => {
    vi.mocked(fetchConnectorTypes).mockResolvedValue([{ ...foreignType(), auth_methods: [] }]);
    renderWorkflow();
    await toReview(/Zeta Source/);
    expect(screen.getByTestId('registration-problem')).toHaveTextContent('offers no authentication method');
    expect(createButton()).toBeDisabled();
  });
});

describe('AF-2 — the POST body is the catalog entry', () => {
  it('Odoo: exact body, initial declaration only, server-owned objects, no forbidden field', async () => {
    registerConnector.mockResolvedValue(createdConnector(ID_A, 'odoo'));
    const type = odooLikeType();
    vi.mocked(fetchConnectorTypes).mockResolvedValue([type]);
    const user = userEvent.setup();
    renderWorkflow();
    await toReview(/^Odoo/, user);
    await user.click(createButton());

    await waitFor(() => expect(registerConnector).toHaveBeenCalledTimes(1));
    const body = registerConnector.mock.calls[0][0];
    expect(body).toEqual({
      connector_type: 'erp', source_system: 'odoo', auth_method: 'api_key', transport_mode: 'polling',
      polling_interval_sec: 300, event_type_definitions: type.initial_event_type_definitions,
      ues_mapping: type.registration_defaults.ues_mapping, retry_policy: type.registration_defaults.retry_policy,
      rate_limit_policy: type.registration_defaults.rate_limit_policy, version: '17.0',
      backfill_supported: true, incremental_sync_supported: true,
    });
    body.event_type_definitions.forEach((d, i) => expect(d).toBe(type.initial_event_type_definitions[i]));
    expect(body.retry_policy).toBe(type.registration_defaults.retry_policy);
    FORBIDDEN_REQUEST_FIELDS.forEach(f => expect(Object.keys(body)).not.toContain(f));
  });

  it('Business Central: exact body, the required declaration, backfill false', async () => {
    registerConnector.mockResolvedValue(createdConnector(ID_A, 'dynamics365_business_central'));
    const type = businessCentralLikeType();
    vi.mocked(fetchConnectorTypes).mockResolvedValue([type]);
    const user = userEvent.setup();
    renderWorkflow();
    await toReview(/Business Central/, user);
    expect(screen.getByLabelText('sales_order_upserted (required)')).toBeDisabled();
    expect(screen.getByLabelText('inventory_ledger_entry_upserted (required)')).toBeDisabled();
    await user.click(createButton());
    await waitFor(() => expect(registerConnector).toHaveBeenCalledTimes(1));
    expect(registerConnector.mock.calls[0][0]).toEqual({
      connector_type: 'erp', source_system: 'dynamics365_business_central', auth_method: 'oauth2',
      transport_mode: 'polling', polling_interval_sec: 300, event_type_definitions: type.initial_event_type_definitions,
      ues_mapping: {}, retry_policy: type.registration_defaults.retry_policy,
      rate_limit_policy: type.registration_defaults.rate_limit_policy, version: 'v2.0',
      backfill_supported: false, incremental_sync_supported: true,
    });
  });

  it('an explicitly added optional type joins the declaration as its catalog object; a locked one cannot be removed', async () => {
    registerConnector.mockResolvedValue(createdConnector(ID_A, 'zeta_system'));
    const type = foreignType();
    vi.mocked(fetchConnectorTypes).mockResolvedValue([type]);
    const user = userEvent.setup();
    renderWorkflow();
    await toReview(/Zeta Source/, user);
    await user.click(within(screen.getByTestId('registration-auth-options')).getByLabelText('mtls'));
    await user.click(within(screen.getByTestId('registration-transport-options')).getByLabelText('webhook'));
    // Attempt to remove locked entries: no effect.
    fireEvent.click(screen.getByTestId('registration-event-zz_alarm_raised'));
    fireEvent.click(screen.getByTestId('registration-event-zz_pulse_recorded'));
    await user.click(screen.getByTestId('registration-event-zz_extra_observed'));
    await user.click(createButton());
    await waitFor(() => expect(registerConnector).toHaveBeenCalledTimes(1));
    const body = registerConnector.mock.calls[0][0];
    expect(body.event_type_definitions.map(d => d.event_type)).toEqual(['zz_pulse_recorded', 'zz_alarm_raised', 'zz_extra_observed']);
    expect(body.event_type_definitions[2]).toBe(type.declarable_event_types[2]);
    expect(body).toMatchObject({ auth_method: 'mtls', transport_mode: 'webhook', version: 'zz-9.1', connector_type: 'industrial' });
    expect('polling_interval_sec' in body).toBe(false);
  });
});

describe('AF-2 — one activation, one POST', () => {
  it('a double click sends one POST; Create is announced pending and stays focusable-disabled', async () => {
    registerConnector.mockReturnValue(new Promise(() => undefined));
    const user = userEvent.setup();
    renderWorkflow();
    await toReview(/^Odoo/, user);
    await user.dblClick(createButton());
    await user.click(createButton());
    expect(registerConnector).toHaveBeenCalledTimes(1);
    expect(createButton()).toHaveAttribute('aria-disabled', 'true');
    expect(createButton()).toHaveTextContent('Creating…');
    expect(screen.getByTestId('registration-creating')).toHaveAttribute('role', 'status');
    expect(screen.getByTestId('add-connector-close')).toBeDisabled();
    expect(screen.getByTestId('registration-back')).toBeDisabled();
  });

  it('Enter plus click while pending sends one POST, and Esc cannot abandon the pending result', async () => {
    registerConnector.mockReturnValue(new Promise(() => undefined));
    const user = userEvent.setup();
    renderWorkflow();
    await toReview(/^Odoo/, user);
    createButton().focus();
    await user.keyboard('{Enter}');
    await user.click(createButton());
    await user.keyboard('{Enter}');
    expect(registerConnector).toHaveBeenCalledTimes(1);
    await user.keyboard('{Escape}');
    expect(screen.getByTestId('registration-review')).toBeInTheDocument();
  });
});

describe('AF-2 — create failures', () => {
  it('422 keeps the review open with the server validation summary; one later click is one new POST', async () => {
    registerConnector
      .mockRejectedValueOnce(new registrationApi.ConnectorRegistrationRejectedError(422, [
        { code: 'VALIDATION_ERROR', message: 'event_type_definitions must contain at least one event type' },
      ]))
      .mockReturnValueOnce(new Promise(() => undefined));
    const user = userEvent.setup();
    renderWorkflow();
    await toReview(/^Odoo/, user);
    await user.click(createButton());
    const alert = await screen.findByTestId('registration-error');
    expect(alert).toHaveAttribute('role', 'alert');
    expect(alert).toHaveTextContent('The connector was not created.');
    expect(alert).toHaveTextContent('event_type_definitions must contain at least one event type');
    expect(screen.getByTestId('registration-review')).toBeInTheDocument();
    expect(onConnectorsChanged).not.toHaveBeenCalled();
    expect(registerConnector).toHaveBeenCalledTimes(1);
    await user.click(createButton());
    expect(registerConnector).toHaveBeenCalledTimes(2);
  });

  it('400 is treated like 422', async () => {
    registerConnector.mockRejectedValue(new registrationApi.ConnectorRegistrationRejectedError(400, [{ code: 'INVALID_JSON', message: 'Request body is not valid JSON' }]));
    const user = userEvent.setup();
    renderWorkflow();
    await toReview(/^Odoo/, user);
    await user.click(createButton());
    expect(await screen.findByTestId('registration-error')).toHaveTextContent('Request body is not valid JSON');
  });

  it('403 shows the shared not-permitted message and blocks Create', async () => {
    registerConnector.mockRejectedValue(new registrationApi.ConnectorRegistrationRejectedError(403, []));
    const user = userEvent.setup();
    renderWorkflow();
    await toReview(/^Odoo/, user);
    await user.click(createButton());
    expect(await screen.findByTestId('registration-error')).toHaveTextContent("You don't have permission to perform this action.");
    expect(createButton()).toBeDisabled();
    expect(registerConnector).toHaveBeenCalledTimes(1);
  });

  it('401 and 409 keep the review with safe copy and no raw server detail', async () => {
    registerConnector
      .mockRejectedValueOnce(new registrationApi.ConnectorRegistrationRejectedError(401, [{ code: 'UNAUTHORIZED', message: 'raw-401-detail' }]))
      .mockRejectedValueOnce(new registrationApi.ConnectorRegistrationRejectedError(409, [{ code: 'CONFLICT', message: 'raw-internal-conflict-detail' }]));
    const user = userEvent.setup();
    renderWorkflow();
    await toReview(/^Odoo/, user);
    await user.click(createButton());
    expect(await screen.findByTestId('registration-error')).toHaveTextContent(/session could not be confirmed/);
    await user.click(createButton());
    await waitFor(() => expect(screen.getByTestId('registration-error')).toHaveTextContent(/conflicts with the current state/));
    expect(screen.queryByText(/raw-401-detail|raw-internal-conflict-detail/)).not.toBeInTheDocument();
  });

  it('an UNKNOWN outcome is reported as uncertain, refreshes the list, offers no Create and sends no second POST', async () => {
    registerConnector.mockRejectedValue(new registrationApi.ConnectorRegistrationOutcomeUnknownError());
    const user = userEvent.setup();
    renderWorkflow();
    await toReview(/^Odoo/, user);
    await user.click(createButton());

    const alert = await screen.findByTestId('registration-uncertain');
    expect(alert).toHaveAttribute('role', 'alert');
    expect(alert).toHaveTextContent(/could not confirm whether the connector was created/);
    expect(alert).toHaveTextContent(/Check it before adding another connector/);
    expect(alert).not.toHaveTextContent(/was not created/);
    expect(onConnectorsChanged).toHaveBeenCalledTimes(1);
    expect(screen.queryByTestId('registration-create')).not.toBeInTheDocument();
    expect(screen.queryByTestId('registration-back')).not.toBeInTheDocument();
    await act(async () => { await new Promise(r => setTimeout(r, 50)); });
    expect(registerConnector).toHaveBeenCalledTimes(1);
    expect(configApi.fetchConfiguration).not.toHaveBeenCalled();

    await user.click(screen.getByTestId('add-connector-close'));
    await waitFor(() => expect(dialogs()).toHaveLength(0));
    expect(screen.getByTestId('add-connector-notice')).toHaveTextContent('Check the connector list before adding another connector.');
    expect(registerConnector).toHaveBeenCalledTimes(1);
  });
});

describe('AF-2 — create success → existing configuration editor', () => {
  it('201 → list refreshed, Add dialog closed, ONE configuration dialog for the returned connector_id', async () => {
    registerConnector.mockResolvedValue(createdConnector(ID_A, 'odoo'));
    const user = userEvent.setup();
    renderWorkflow();
    await toReview(/^Odoo/, user);
    await user.click(createButton());

    expect(await screen.findByTestId('config-intro')).toHaveTextContent(
      'The connector was created. Enter its configuration now, or close and finish later from its connector row.');
    await waitFor(() => expect(dialogs()).toHaveLength(1));
    const dialog = dialogs()[0];
    expect(dialog).toHaveAttribute('aria-modal', 'true');
    expect(document.getElementById(dialog.getAttribute('aria-labelledby')!)).toHaveTextContent('Connector configuration');
    expect(screen.queryByTestId('registration-review')).not.toBeInTheDocument();
    expect(onConnectorsChanged).toHaveBeenCalledTimes(1);
    await waitFor(() => expect(configApi.fetchConfiguration).toHaveBeenCalledWith(ID_A));
    expect(configApi.fetchConfigurationSchema).toHaveBeenCalledWith(ID_A);
    // The workflow's editor brings no second Configure button.
    expect(screen.queryByTestId('configure-connector')).not.toBeInTheDocument();
    expect(screen.queryByText(/Verified|Connected|Ready to sync/)).not.toBeInTheDocument();
  });

  it('save → one coordinated PUT for that id with If-Match and the secret action; secret dropped; list refreshed; VERIFY opens', async () => {
    registerConnector.mockResolvedValue(createdConnector(ID_A, 'odoo'));
    const user = userEvent.setup();
    renderWorkflow();
    await toReview(/^Odoo/, user);
    await user.click(createButton());
    await typeInto(user, await screen.findByTestId('config-input-url'), 'https://source.example.test');
    await user.click(screen.getByTestId('secret-set-api_key'));
    await typeInto(user, screen.getByTestId('secret-input-api_key'), SECRET);
    await user.click(screen.getByTestId('config-save'));

    // AF-3: a successful save closes the editor and opens VERIFY (a separate dialog) — no test is run for the user.
    await screen.findByTestId('verify-section');
    expect(configApi.saveConfiguration).toHaveBeenCalledTimes(1);
    expect(configApi.saveConfiguration).toHaveBeenCalledWith(ID_A, `"cfg-1:0:${ID_A}"`, {
      schema_version: 1,
      values: { url: 'https://source.example.test' },
      secrets: [{ key: 'api_key', action: 'set', value: SECRET }],
    });
    expect(onConnectorsChanged).toHaveBeenCalledTimes(2);
    expect(screen.queryByTestId('secret-input-api_key')).not.toBeInTheDocument();
    expect(document.body.innerHTML).not.toContain(SECRET);

    await waitFor(() => expect(dialogs()).toHaveLength(1));
    await user.click(screen.getByTestId('verify-finish'));
    await waitFor(() => expect(dialogs()).toHaveLength(0));
    const notice = screen.getByTestId('add-connector-notice');
    expect(notice).toHaveTextContent('The connector was created and configured. Its connection is not verified yet.');
    expect(notice).not.toHaveTextContent(/connection verified|connected|ready/i);
    expect(registerConnector).toHaveBeenCalledTimes(1);
  });

  it('configuration failure after create: connector stays, recoverable copy, no second POST, no delete', async () => {
    registerConnector.mockResolvedValue(createdConnector(ID_A, 'odoo'));
    vi.mocked(configApi.saveConfiguration).mockRejectedValue(new ApiError('Configuration could not be saved (503)', 503));
    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    const user = userEvent.setup();
    renderWorkflow();
    await toReview(/^Odoo/, user);
    await user.click(createButton());
    await user.click(await screen.findByTestId('secret-set-api_key'));
    await typeInto(user, screen.getByTestId('secret-input-api_key'), SECRET);
    await user.click(screen.getByTestId('config-save'));

    expect(await screen.findByTestId('config-save-error')).toHaveTextContent('The configuration could not be saved.');
    expect(screen.getByTestId('config-save-error')).not.toHaveTextContent(SECRET);
    expect(configApi.saveConfiguration).toHaveBeenCalledTimes(1);
    expect(screen.getByTestId('config-intro')).toHaveTextContent('finish later from its connector row');

    await user.click(within(dialogs()[0]).getByRole('button', { name: 'Close', hidden: true }));
    await waitFor(() => expect(dialogs()).toHaveLength(0));
    expect(screen.getByTestId('add-connector-notice')).toHaveTextContent(
      'The connector was created. You can finish configuration from its connector row.');
    expect(screen.getByTestId('add-connector-notice')).not.toHaveTextContent(/rolled back|removed|deleted|discard/i);
    expect(registerConnector).toHaveBeenCalledTimes(1);
    expect(configApi.saveConfiguration).toHaveBeenCalledTimes(1);
    expect(fetchSpy).not.toHaveBeenCalled();
  });

  it('configuration cancel after create: connector stays, no rollback, nothing stored in the browser', async () => {
    registerConnector.mockResolvedValue(createdConnector(ID_A, 'odoo'));
    const setItem = vi.spyOn(Storage.prototype, 'setItem');
    const user = userEvent.setup();
    renderWorkflow();
    await toReview(/^Odoo/, user);
    await user.click(createButton());
    await screen.findByTestId('config-intro');
    await user.keyboard('{Escape}');
    await waitFor(() => expect(dialogs()).toHaveLength(0));
    expect(screen.getByTestId('add-connector-notice')).toHaveTextContent('You can finish configuration from its connector row.');
    expect(configApi.saveConfiguration).not.toHaveBeenCalled();
    expect(registerConnector).toHaveBeenCalledTimes(1);
    expect(setItem).not.toHaveBeenCalled();
  });

  it('typed secrets never reach storage, the URL, history or the console', async () => {
    registerConnector.mockResolvedValue(createdConnector(ID_A, 'odoo'));
    const setItem = vi.spyOn(Storage.prototype, 'setItem');
    const pushState = vi.spyOn(window.history, 'pushState');
    const replaceState = vi.spyOn(window.history, 'replaceState');
    const logs = (['log', 'info', 'warn', 'error', 'debug'] as const).map(m => vi.spyOn(console, m).mockImplementation(() => undefined));
    const user = userEvent.setup();
    renderWorkflow();
    await toReview(/^Odoo/, user);
    await user.click(createButton());
    await user.click(await screen.findByTestId('secret-set-api_key'));
    await typeInto(user, screen.getByTestId('secret-input-api_key'), SECRET);
    await user.click(screen.getByTestId('config-save'));
    await screen.findByTestId('verify-section');

    expect(setItem).not.toHaveBeenCalled();
    expect(pushState).not.toHaveBeenCalled();
    expect(replaceState).not.toHaveBeenCalled();
    expect(window.location.href).not.toContain(SECRET);
    for (const spy of logs) for (const call of spy.mock.calls) expect(JSON.stringify(call)).not.toContain(SECRET);
    expect(window.localStorage.length).toBe(0);
    expect(window.sessionStorage.length).toBe(0);
  });

  it('two same-source connectors: the second configuration targets exactly the second returned connector_id', async () => {
    registerConnector
      .mockResolvedValueOnce(createdConnector(ID_A, 'odoo'))
      .mockResolvedValueOnce(createdConnector(ID_B, 'odoo'));
    const user = userEvent.setup();
    renderWorkflow();

    await toReview(/^Odoo/, user);
    await user.click(createButton());
    await waitFor(() => expect(configApi.fetchConfiguration).toHaveBeenCalledWith(ID_A));
    await user.keyboard('{Escape}');
    await waitFor(() => expect(dialogs()).toHaveLength(0));

    vi.mocked(configApi.fetchConfiguration).mockClear();
    vi.mocked(configApi.fetchConfigurationSchema).mockClear();
    await toReview(/^Odoo/, user);
    await user.click(createButton());
    await waitFor(() => expect(configApi.fetchConfiguration).toHaveBeenCalled());
    expect(vi.mocked(configApi.fetchConfiguration).mock.calls.map(c => c[0])).toEqual([ID_B]);
    expect(vi.mocked(configApi.fetchConfigurationSchema).mock.calls.map(c => c[0])).toEqual([ID_B]);

    await typeInto(user, await screen.findByTestId('config-input-url'), 'https://second.example.test');
    await user.click(screen.getByTestId('config-save'));
    await screen.findByTestId('verify-section');
    expect(vi.mocked(configApi.saveConfiguration).mock.calls.map(c => c[0])).toEqual([ID_B]);
    expect(registerConnector).toHaveBeenCalledTimes(2);
  });

  it('a remount after POST carries no wizard state: recovery is the persisted list, not browser storage', async () => {
    registerConnector.mockResolvedValue(createdConnector(ID_A, 'odoo'));
    const getItem = vi.spyOn(Storage.prototype, 'getItem');
    const user = userEvent.setup();
    const view = renderWorkflow();
    await toReview(/^Odoo/, user);
    await user.click(createButton());
    await screen.findByTestId('config-intro');
    view.unmount();

    renderWorkflow();
    expect(dialogs()).toHaveLength(0);
    expect(screen.queryByTestId('add-connector-notice')).not.toBeInTheDocument();
    expect(getItem).not.toHaveBeenCalled();
    expect(registerConnector).toHaveBeenCalledTimes(1);
  });
});

describe('AF-2 — source guards', () => {
  const FILES = [
    'src/components/AddConnectorDialog.tsx',
    'src/connectors/connectorRegistration.ts',
    'src/services/connectorRegistrationApi.ts',
    'src/types/connectorRegistration.ts',
  ];
  const code = (file: string) => readFileSync(resolve(process.cwd(), file), 'utf8')
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .replace(/(^|[^:])\/\/.*$/gm, '$1')
    .replace(/\{\/\*[\s\S]*?\*\/\}/g, '');

  it('no credential_ref, organization, Vault path, storage, dynamic import, free JSON or free-text event input', () => {
    for (const file of FILES) {
      const text = code(file);
      expect(text, file).not.toMatch(/credential_ref|credentialRef|organization|vault|secret_path/i);
      expect(text, file).not.toMatch(/localStorage|sessionStorage|indexedDB|document\.cookie|history\.(push|replace)State/);
      expect(text, file).not.toMatch(/import\(|eval\(|new Function/);
      expect(text, file).not.toMatch(/JSON\.parse|<textarea|<Textarea|<Input|type="text"|contentEditable/);
    }
  });

  it('no delete / rollback, and no AF-3 / AF-4 execution or capability calls', () => {
    for (const file of FILES) {
      const text = code(file);
      expect(text, file).not.toMatch(/DELETE|deleteConnector|rollback|rolled back|undo/i);
      expect(text, file).not.toMatch(/test-connection|testConnector|runConnectorDiscovery|syncConnector|\/sync\b|backfillConnector|\/backfill|\/capabilities|executionApi/i);
    }
  });

  it('exactly one POST call site, in the client, outside any loop; the dialog calls it from one place', () => {
    const api = code('src/services/connectorRegistrationApi.ts');
    expect(api.match(/apiFetch\(/g)).toHaveLength(1);
    expect(api).not.toMatch(/\bfor\s*\(|\bwhile\s*\(|setTimeout|setInterval|retry/i);
    const dialog = code('src/components/AddConnectorDialog.tsx');
    expect(dialog.match(/registerConnector\(/g)).toHaveLength(1);
    expect(dialog).not.toMatch(/setInterval/);
    // The one timer opens the configuration editor (a navigation deferral); it can never re-send a registration.
    // The one timer opens the NEXT dialog (configure / verify) after the previous surface unmounts — navigation only.
    expect(dialog.match(/setTimeout\(/g)).toHaveLength(1);
    expect(dialog).toMatch(/openTimer\.current = window\.setTimeout\(\(\) => \{\n\s+if \(next === 'configure'\) setConfigureOpen\(true\);\n\s+else \{ setVerifyKey\(k => k \+ 1\); setVerifyOpen\(true\); \}\n\s+\}, 0\);/);
  });

  it('never identifies a created connector by source_system — only the returned connector_id', () => {
    const dialog = code('src/components/AddConnectorDialog.tsx');
    // The only source_system comparison is the catalog TYPE lookup.
    expect(dialog.match(/source_system\s*===/g)).toHaveLength(1);
    expect(dialog).toMatch(/catalog\.types\.find\(t => t\.source_system === selected\)/);
    expect(dialog).not.toMatch(/created\.source_system|connectors\.find|\.filter\(c => c\.source_system/);
    expect(dialog).toMatch(/setCreatedId\(created\.connector_id\)/);
  });

  it('no adapter name, event name or registration constant is written into the Add-flow source', () => {
    for (const file of FILES) {
      const text = code(file);
      expect(text, file).not.toMatch(/['"]odoo['"]|dynamics365|Business Central|sale_order|api_key|client_secret|oauth2|'17\.0'|'v2\.0'|orqentra\.dlq|exponential|max_retries:\s*\d|burst_ceiling:\s*\d/);
    }
  });
});

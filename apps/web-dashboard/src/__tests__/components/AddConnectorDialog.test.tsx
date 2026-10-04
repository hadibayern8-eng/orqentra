import { describe, it, expect, vi, beforeEach } from 'vitest';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { render, screen, waitFor, within, act, configure } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { AddConnectorDialog } from '@/components/AddConnectorDialog';
import { fetchConnectorTypes } from '@/services/connectorTypesApi';
import { ApiError } from '@/auth/apiClient';
import type { ConnectorType } from '@/types/connectorType';

/**
 * AF-1 — Add Connector entry + type choice. The dialog reads ONLY the server catalog, offers exactly its entries in its
 * order, keeps one selection in memory, creates nothing, and collects no configuration or secret.
 */

vi.mock('@/services/connectorTypesApi', () => ({ fetchConnectorTypes: vi.fn() }));

// Fluent's dialog motion and its focus manager (Tabster) settle asynchronously; under a loaded full-suite run that can
// exceed the 1 s default. Condition-based waits only get more headroom — there is no fixed delay anywhere in this file.
configure({ asyncUtilTimeout: 5000 });
// The first test also pays Fluent's cold first render; give each test headroom above the async-query timeout.
vi.setConfig({ testTimeout: 20_000 });

function type(source_system: string, display_name: string, connector_type = 'erp'): ConnectorType {
  return {
    source_system, display_name, connector_type,
    capabilities: ['sync'], auth_methods: ['oauth2'], transport_modes: ['polling'], default_polling_interval_sec: 300,
    declarable_event_types: [], required_event_types: [], initial_event_type_definitions: [],
    registration_defaults: {
      retry_policy: { max_retries: 3, backoff_strategy: 'exponential', dlq_topic: 'orqentra.dlq.pipeline' },
      rate_limit_policy: { max_requests_per_minute: 60, burst_ceiling: 10 },
      ues_mapping: {}, version: 'v1', backfill_supported: false, incremental_sync_supported: true,
    },
  };
}

// Deliberately NOT the production order or names: the dialog must render whatever the server returns, as returned.
const CATALOG = [type('zeta_system', 'Zeta Source'), type('alpha_system', 'Alpha Source', 'collaboration')];

function renderDialog() {
  return render(<FluentProvider theme={webLightTheme}><AddConnectorDialog /></FluentProvider>);
}

async function open(user = userEvent.setup()) {
  renderDialog();
  await user.click(screen.getByRole('button', { name: 'Add Connector' }));
  return user;
}

beforeEach(() => {
  vi.mocked(fetchConnectorTypes).mockReset();
  vi.mocked(fetchConnectorTypes).mockResolvedValue(CATALOG);
});

describe('AddConnectorDialog — opening', () => {
  it('opens one modal, titled and described, with the Fluent focus trap engaged, and reads the catalog once', async () => {
    await open();
    // Located in the DOM ({ hidden: true }): in jsdom, Fluent's focus manager (Tabster) moves focus into the modal
    // asynchronously and, under load, may leave the surface aria-hidden until it does. The accessible structure is
    // asserted directly; real-browser focus entry is part of the AF-5 browser / accessibility closeout.
    const dialog = await screen.findByRole('dialog', { hidden: true });
    expect(dialog).toHaveAttribute('aria-modal', 'true');
    expect(document.getElementById(dialog.getAttribute('aria-labelledby')!)).toHaveTextContent('Add Connector');
    expect(document.getElementById(dialog.getAttribute('aria-describedby')!))
      .toHaveTextContent('Choose the system you want to connect.');
    expect(dialog.getAttribute('data-tabster')).toMatch(/"modalizer":\{[^}]*"isTrapped":true/);
    await screen.findByTestId('connector-type-options');
    expect(fetchConnectorTypes).toHaveBeenCalledTimes(1);
  });

  it('opens from the keyboard', async () => {
    const user = userEvent.setup();
    renderDialog();
    screen.getByRole('button', { name: 'Add Connector' }).focus();
    await user.keyboard('{Enter}');
    expect(await screen.findByRole('dialog', { hidden: true })).toBeInTheDocument();
  });

  it('never opens two dialogs or storms the catalog on repeated clicks', async () => {
    const user = userEvent.setup();
    renderDialog();
    const button = screen.getByRole('button', { name: 'Add Connector' });
    await user.click(button);
    await user.click(button).catch(() => undefined);
    await screen.findByTestId('connector-type-options');
    // Counted in the DOM ({ hidden: true }): Tabster may briefly mark the open dialog aria-hidden after a pointer click.
    expect(screen.getAllByRole('dialog', { hidden: true })).toHaveLength(1);
    expect(fetchConnectorTypes).toHaveBeenCalledTimes(1);
  });
});

describe('AddConnectorDialog — the server catalog is the only type list', () => {
  it('renders exactly the returned entries, in the returned order, labelled by display_name', async () => {
    await open();
    const radios = await screen.findAllByRole('radio', { hidden: true });
    expect(radios.map(r => r.getAttribute('value'))).toEqual(['zeta_system', 'alpha_system']);
    expect(screen.getByLabelText(/Zeta Source/)).toBeInTheDocument();
    expect(screen.getByLabelText(/Alpha Source/)).toBeInTheDocument();
    expect(screen.queryByText(/Odoo|Business Central/)).not.toBeInTheDocument();
  });

  it('renders a type no frontend adapter component exists for, without crashing or dropping it', async () => {
    vi.mocked(fetchConnectorTypes).mockResolvedValue([...CATALOG, type('future_registered_system', 'Future System')]);
    await open();
    expect(await screen.findAllByRole('radio', { hidden: true })).toHaveLength(3);
    expect(screen.getByLabelText(/Future System/)).toBeInTheDocument();
  });

  it('allows exactly one selection, by source_system, and drops it when closed', async () => {
    // Selection STATE, read with { hidden: true }: in jsdom a pointer click can briefly move focus outside the modal, and
    // Fluent's focus manager (Tabster) then marks the open dialog aria-hidden until focus settles. Keyboard and focus
    // behaviour are asserted by their own tests; this one is about which value is checked.
    const radios = () => screen.getAllByRole('radio', { hidden: true });
    const user = await open();
    await user.click(await screen.findByLabelText(/Zeta Source/));
    await user.click(screen.getByLabelText(/Alpha Source/));
    expect(radios().filter(r => (r as HTMLInputElement).checked).map(r => r.getAttribute('value'))).toEqual(['alpha_system']);

    await user.click(screen.getByTestId('add-connector-close'));
    await waitFor(() => expect(screen.queryByRole('dialog', { hidden: true })).not.toBeInTheDocument());
    await user.click(screen.getByRole('button', { name: 'Add Connector' }));
    await waitFor(() => expect(radios()).toHaveLength(2));
    expect(radios().filter(r => (r as HTMLInputElement).checked)).toHaveLength(0);
  });

  it('selects with the keyboard', async () => {
    // Radios located with { hidden: true }: under a loaded full-suite run Tabster may still have the surface aria-hidden
    // (the jsdom artifact described above). The behaviour asserted — arrow-key selection — is unaffected.
    const user = await open();
    const first = (await screen.findAllByRole('radio', { hidden: true }))[0];
    first.focus();
    await user.keyboard('{ArrowDown}');
    await waitFor(() =>
      expect(screen.getAllByRole('radio', { hidden: true }).filter(r => (r as HTMLInputElement).checked)).toHaveLength(1));
  });
});

describe('AddConnectorDialog — loading, empty and error states', () => {
  it('shows an announced spinner and no choices while loading', async () => {
    vi.mocked(fetchConnectorTypes).mockReturnValue(new Promise(() => undefined));
    await open();
    const status = await screen.findByTestId('connector-types-loading');
    expect(status).toHaveAttribute('role', 'status');
    expect(screen.queryAllByRole('radio', { hidden: true })).toHaveLength(0);
  });

  it('shows a safe empty state for an empty catalog, never synthetic choices', async () => {
    vi.mocked(fetchConnectorTypes).mockResolvedValue([]);
    await open();
    expect(await screen.findByText('No connector types are currently available.')).toBeInTheDocument();
    expect(screen.queryAllByRole('radio', { hidden: true })).toHaveLength(0);
    expect(screen.queryByTestId('connector-types-error')).not.toBeInTheDocument();
  });

  it('shows a generic error with Retry; one Retry is one new GET', async () => {
    vi.mocked(fetchConnectorTypes)
      .mockRejectedValueOnce(new ApiError('Request failed: 503', 503))
      .mockResolvedValueOnce(CATALOG);
    const user = await open();
    const error = await screen.findByTestId('connector-types-error');
    expect(error).toHaveAttribute('role', 'alert');
    expect(error).toHaveTextContent('Connector types could not be loaded. Try again.');
    expect(screen.queryAllByRole('radio', { hidden: true })).toHaveLength(0);
    expect(screen.getByRole('dialog', { hidden: true })).toBeInTheDocument();

    await user.click(screen.getByTestId('connector-types-retry'));
    expect(await screen.findAllByRole('radio', { hidden: true })).toHaveLength(2);
    expect(fetchConnectorTypes).toHaveBeenCalledTimes(2);
  });

  it('a network failure is the same generic, retryable error', async () => {
    vi.mocked(fetchConnectorTypes).mockRejectedValue(new TypeError('Failed to fetch'));
    await open();
    expect(await screen.findByTestId('connector-types-error')).toHaveTextContent('could not be loaded');
    expect(screen.getByTestId('connector-types-retry')).toBeInTheDocument();
  });

  it('a 403 shows the not-permitted message, no catalog and no automatic or offered retry', async () => {
    vi.mocked(fetchConnectorTypes).mockRejectedValue(new ApiError('Forbidden', 403));
    await open();
    expect(await screen.findByTestId('connector-types-error')).toHaveTextContent("You don't have permission to perform this action.");
    expect(screen.queryByTestId('connector-types-retry')).not.toBeInTheDocument();
    expect(screen.queryAllByRole('radio', { hidden: true })).toHaveLength(0);
    expect(fetchConnectorTypes).toHaveBeenCalledTimes(1);
  });

  it('a 401 (after the shared client already tried to refresh) is a safe error, not a crash', async () => {
    vi.mocked(fetchConnectorTypes).mockRejectedValue(new ApiError('Request failed: 401', 401));
    await open();
    expect(await screen.findByTestId('connector-types-error')).toBeInTheDocument();
    expect(screen.queryAllByRole('radio', { hidden: true })).toHaveLength(0);
  });
});

describe('AddConnectorDialog — closing', () => {
  it('Esc closes and focus returns to Add Connector', async () => {
    const user = await open();
    await screen.findByTestId('connector-type-options');
    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('dialog', { hidden: true })).not.toBeInTheDocument());
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Add Connector' }));
  });

  it('Close works from the keyboard', async () => {
    const user = await open();
    screen.getByTestId('add-connector-close').focus();
    await user.keyboard('{Enter}');
    await waitFor(() => expect(screen.queryByRole('dialog', { hidden: true })).not.toBeInTheDocument());
  });

  it('closing while the catalog is loading ignores the late response', async () => {
    let resolveCatalog: (v: ConnectorType[]) => void = () => undefined;
    vi.mocked(fetchConnectorTypes).mockReturnValue(new Promise(r => { resolveCatalog = r; }));
    const errors = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const user = await open();
    await user.click(screen.getByTestId('add-connector-close'));
    await waitFor(() => expect(screen.queryByRole('dialog', { hidden: true })).not.toBeInTheDocument());
    await act(async () => { resolveCatalog(CATALOG); });
    expect(screen.queryByRole('dialog', { hidden: true })).not.toBeInTheDocument();
    expect(errors).not.toHaveBeenCalled();
    errors.mockRestore();
  });
});

describe('AddConnectorDialog — scope and security', () => {
  it('the TYPE step collects nothing: no text, password, checkbox or organization control in the dialog', async () => {
    await open();
    const dialog = await screen.findByRole('dialog', { hidden: true });
    await screen.findByTestId('connector-type-options');
    expect(within(dialog).queryAllByRole('textbox')).toHaveLength(0);
    expect(within(dialog).queryAllByRole('checkbox')).toHaveLength(0);
    expect(within(dialog).queryAllByRole('combobox')).toHaveLength(0);
    expect(dialog.querySelectorAll('input[type="password"]')).toHaveLength(0);
    expect(within(dialog).queryByText(/organization|secret|password|api key|credential/i)).not.toBeInTheDocument();
    // AF-2: the TYPE step's only forward action is Next — disabled until a type is chosen, and it persists nothing.
    // Create belongs to the registration review (see AddConnectorWorkflow.test.tsx).
    expect(within(dialog).queryByRole('button', { name: /create|continue|save/i, hidden: true })).not.toBeInTheDocument();
    expect(screen.getByTestId('add-connector-next')).toBeDisabled();
  });

  it('writes nothing to browser storage', async () => {
    const local = vi.spyOn(Storage.prototype, 'setItem');
    const user = await open();
    await user.click(await screen.findByLabelText(/Zeta Source/));
    expect(local).not.toHaveBeenCalled();
    local.mockRestore();
  });

  it('the dialog source itself sends no request, configures nothing directly, loads by source_system or stores anything', () => {
    // AF-2 registers through the typed client (connectorRegistrationApi) and configures through the existing panel; the
    // dialog file still carries no HTTP method, configuration call, dynamic import, storage or adapter literal.
    for (const file of ['src/components/AddConnectorDialog.tsx', 'src/services/connectorTypesApi.ts']) {
      const text = readFileSync(resolve(process.cwd(), file), 'utf8');
      expect(text).not.toMatch(/apiSend|method:\s*'(POST|PUT|PATCH|DELETE)'|saveConfiguration|\/configuration/);
      expect(text).not.toMatch(/import\(|localStorage|sessionStorage|type="password"|eval\(/);
      expect(text).not.toMatch(/['"]odoo['"]|dynamics365|Business Central/);
    }
  });
});

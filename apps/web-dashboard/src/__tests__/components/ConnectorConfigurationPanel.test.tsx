import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ConnectorConfigurationPanel } from '@/components/ConnectorConfigurationPanel';
import * as api from '@/services/connectorConfigurationApi';
import type {
  AdoptionState, ConfigurationResponse, ConfigurationSchemaResponse,
} from '@/types/connectorConfiguration';

vi.mock('@/services/connectorConfigurationApi', async () => {
  const actual = await vi.importActual<typeof api>('@/services/connectorConfigurationApi');
  return {
    ...actual,
    fetchConfigurationSchema: vi.fn(),
    fetchConfiguration: vi.fn(),
    saveConfiguration: vi.fn(),
  };
});

const CONNECTOR = 'c1000000-0000-4000-8000-000000000001';

const schema: ConfigurationSchemaResponse = {
  connector_id: CONNECTOR,
  source_system: 'odoo',
  schema_version: 1,
  configuration_schema_version: 1,
  adoption_state: 'generic_active',
  fields: [
    { key: 'url', label: 'Instance URL', type: 'Uri', required: true, secret: false, group: 'Connection', order: 10 },
    { key: 'database', label: 'Database', type: 'String', required: true, secret: false, group: 'Connection', order: 20 },
    { key: 'api_key', label: 'API Key', type: 'String', required: true, secret: true, group: 'Connection', order: 30 },
    { key: 'mode', label: 'Mode', type: 'Enum', required: false, secret: false, allowed_values: ['auto', 'xmlrpc'], group: 'Advanced', order: 40 },
  ],
};

function config(overrides: Partial<ConfigurationResponse> = {}): ConfigurationResponse {
  return {
    connector_id: CONNECTOR,
    source_system: 'odoo',
    provider_schema_version: 1,
    configuration_schema_version: 1,
    configuration_revision: 3,
    verified_configuration_revision: 3,
    configuration_verified: true,
    adoption_state: 'generic_active',
    recovery_required: false,
    values: { url: 'https://odoo.example.com', database: 'main', mode: 'auto' },
    secrets_status: 'available',
    secrets: [{ key: 'api_key', configured: true }],
    ...overrides,
  };
}

function arrange(configuration: ConfigurationResponse = config(), etag = '"cfg-1:3"') {
  vi.mocked(api.fetchConfigurationSchema).mockResolvedValue({
    ...schema, adoption_state: configuration.adoption_state,
  });
  vi.mocked(api.fetchConfiguration).mockResolvedValue({ configuration, etag });
  vi.mocked(api.saveConfiguration).mockResolvedValue({
    configuration: { ...configuration, configuration_revision: configuration.configuration_revision + 1 },
    etag: `"cfg-1:${configuration.configuration_revision + 1}"`,
  });
}

async function open() {
  render(
    <FluentProvider theme={webLightTheme}>
      <ConnectorConfigurationPanel connectorId={CONNECTOR} />
    </FluentProvider>,
  );
  await userEvent.click(screen.getByTestId('configure-connector'));
  await waitFor(() => screen.getByTestId('config-adoption-state'));
}

beforeEach(() => vi.clearAllMocks());
afterEach(() => vi.restoreAllMocks());

describe('schema-driven rendering', () => {
  it('renders a control per declared field, from the SERVER schema', async () => {
    arrange();
    await open();

    for (const key of ['url', 'database', 'mode']) {
      expect(screen.getByTestId(`config-input-${key}`)).toBeInTheDocument();
    }
    // The secret gets a state badge and an action, never a value input up front.
    expect(screen.getByTestId('secret-state-api_key')).toBeInTheDocument();
  });

  it('loads stored values into the form', async () => {
    arrange();
    await open();

    expect(screen.getByTestId('config-input-url')).toHaveValue('https://odoo.example.com');
    expect(screen.getByTestId('config-input-database')).toHaveValue('main');
  });
});

describe('secret handling', () => {
  /**
   * A SECRET INPUT IS NEVER PREFILLED — not with the value, and not with a masked placeholder of
   * the right length, which would leak the one property worth protecting.
   */
  it('never renders an input containing an existing secret', async () => {
    arrange();
    await open();

    expect(screen.queryByTestId('secret-input-api_key')).toBeNull();
    expect(screen.getByTestId('secret-state-api_key')).toHaveTextContent('Configured');
  });

  it('reveals an empty input only after the user chooses to replace', async () => {
    arrange();
    await open();

    await userEvent.click(screen.getByTestId('secret-set-api_key'));

    const input = screen.getByTestId('secret-input-api_key');
    expect(input).toHaveValue('');
  });

  it('retains by default: a save with no secret action sends no secrets at all', async () => {
    arrange();
    await open();

    await userEvent.clear(screen.getByTestId('config-input-database'));
    await userEvent.type(screen.getByTestId('config-input-database'), 'other');
    await userEvent.click(screen.getByTestId('config-save'));

    await waitFor(() => expect(api.saveConfiguration).toHaveBeenCalled());
    const [, , request] = vi.mocked(api.saveConfiguration).mock.calls[0];
    expect(request.secrets).toBeUndefined();
  });

  it('sends set with the typed value exactly once', async () => {
    arrange();
    await open();

    await userEvent.click(screen.getByTestId('secret-set-api_key'));
    await userEvent.type(screen.getByTestId('secret-input-api_key'), 'brand-new-key');
    await userEvent.click(screen.getByTestId('config-save'));

    await waitFor(() => expect(api.saveConfiguration).toHaveBeenCalled());
    const [, , request] = vi.mocked(api.saveConfiguration).mock.calls[0];
    expect(request.secrets).toEqual([{ key: 'api_key', action: 'set', value: 'brand-new-key' }]);
  });

  /**
   * THE TYPED SECRET IS DROPPED AFTER A SUCCESSFUL SAVE. It exists in component state for exactly
   * as long as it takes to send it once.
   */
  it('clears the typed secret from the form after saving', async () => {
    arrange();
    await open();

    await userEvent.click(screen.getByTestId('secret-set-api_key'));
    await userEvent.type(screen.getByTestId('secret-input-api_key'), 'brand-new-key');
    await userEvent.click(screen.getByTestId('config-save'));

    await waitFor(() => screen.getByTestId('config-save-success'));
    expect(screen.queryByTestId('secret-input-api_key')).toBeNull();
  });

  it('never writes a secret to browser storage', async () => {
    arrange();
    await open();

    await userEvent.click(screen.getByTestId('secret-set-api_key'));
    await userEvent.type(screen.getByTestId('secret-input-api_key'), 'brand-new-key');
    await userEvent.click(screen.getByTestId('config-save'));
    await waitFor(() => screen.getByTestId('config-save-success'));

    const stored = [
      ...Object.values({ ...localStorage }),
      ...Object.values({ ...sessionStorage }),
    ].join(' ');
    expect(stored).not.toContain('brand-new-key');
  });

  it('shows a Clear action only for an optional secret that is actually configured', async () => {
    arrange();
    await open();

    // api_key is REQUIRED, so it can be replaced but never cleared.
    expect(screen.queryByTestId('secret-clear-api_key')).toBeNull();
  });
});

describe('ETag concurrency', () => {
  it('writes back the exact tag it read', async () => {
    arrange(config(), '"cfg-1:3"');
    await open();

    await userEvent.click(screen.getByTestId('config-save'));

    await waitFor(() => expect(api.saveConfiguration).toHaveBeenCalled());
    const [, ifMatch] = vi.mocked(api.saveConfiguration).mock.calls[0];
    expect(ifMatch).toBe('"cfg-1:3"');
  });

  it('on a stale tag it reloads instead of retrying', async () => {
    arrange();
    vi.mocked(api.saveConfiguration).mockRejectedValueOnce(
      new api.ConfigurationConflictError('This connector changed while you were editing it.'),
    );
    await open();

    const loadsBefore = vi.mocked(api.fetchConfiguration).mock.calls.length;
    await userEvent.click(screen.getByTestId('config-save'));

    await waitFor(() => screen.getByTestId('config-save-error'));
    expect(screen.getByTestId('config-save-error')).toHaveTextContent('changed while you were editing');
    // Reloaded, and NOT retried: still exactly one save attempt.
    expect(vi.mocked(api.fetchConfiguration).mock.calls.length).toBeGreaterThan(loadsBefore);
    expect(vi.mocked(api.saveConfiguration)).toHaveBeenCalledTimes(1);
  });

  it('renders server field errors against their fields', async () => {
    arrange();
    vi.mocked(api.saveConfiguration).mockRejectedValueOnce(
      new api.ConfigurationValidationError([
        { code: 'CONFIGURATION_VALIDATION_ERROR', message: 'Provide the instance base URL.', field: 'url' },
      ]),
    );
    await open();

    await userEvent.click(screen.getByTestId('config-save'));

    await waitFor(() => screen.getByText('Provide the instance base URL.'));
  });
});

describe('ownership states', () => {
  it.each([
    ['legacy_managed' as AdoptionState, 'Legacy configuration'],
    ['legacy_adoption_candidate' as AdoptionState, 'awaiting verification'],
  ])('%s renders read-only with no editable inputs', async (state, expected) => {
    arrange(config({ adoption_state: state, configuration_verified: false }));
    await open();

    expect(screen.getByTestId('config-state-headline')).toHaveTextContent(expected);
    expect(screen.getByTestId('config-save')).toBeDisabled();
    expect(screen.getByTestId('config-input-url')).toBeDisabled();

    // NOT rendered-and-disabled: ABSENT. A disabled Replace still advertises that this screen
    // changes the secret, and in these states the generic document does not own the credential.
    expect(screen.queryByTestId('secret-set-api_key')).toBeNull();
    expect(screen.queryByTestId('secret-clear-api_key')).toBeNull();
    expect(screen.queryByTestId('secret-input-api_key')).toBeNull();
    // The state itself is still reported.
    expect(screen.getByTestId('secret-state-api_key')).toBeInTheDocument();
  });

  it.each([
    ['generic_initial_unverified' as AdoptionState],
    ['generic_unverified_update' as AdoptionState],
    ['generic_active' as AdoptionState],
    ['unconfigured' as AdoptionState],
  ])('%s is editable', async state => {
    arrange(config({ adoption_state: state }));
    await open();

    expect(screen.getByTestId('config-save')).toBeEnabled();
    expect(screen.getByTestId('config-input-url')).toBeEnabled();
    // The mirror of the legacy case: generic states DO offer the secret control.
    expect(screen.getByTestId('secret-set-api_key')).toBeEnabled();
  });

  it('recovery_required disables everything and explains it without internals', async () => {
    arrange(config({ recovery_required: true, secrets_status: 'recovery_required', secrets: null }));
    await open();

    expect(screen.getByTestId('config-save')).toBeDisabled();
    expect(screen.queryByTestId('secret-set-api_key')).toBeNull();

    const text = screen.getByTestId('config-state-headline').textContent!.toLowerCase();
    for (const forbidden of ['vault', 'mutation', 'credential_ref']) {
      expect(text).not.toContain(forbidden);
    }
  });

  it('warns when secret state could not be determined', async () => {
    arrange(config({ secrets_status: 'unavailable', secrets: null }));
    await open();

    expect(screen.getByTestId('config-secret-status')).toHaveTextContent('could not be checked');
    expect(screen.getByTestId('secret-state-api_key')).toHaveTextContent('Unknown');
  });

  it('shows Not configured when the store answered and nothing is stored', async () => {
    arrange(config({
      secrets_status: 'not_configured',
      secrets: [{ key: 'api_key', configured: false }],
    }));
    await open();

    expect(screen.getByTestId('secret-state-api_key')).toHaveTextContent('Not configured');
  });
});

describe('what the panel must never offer', () => {
  it('has no adopt or activate control', async () => {
    arrange(config({ adoption_state: 'legacy_managed' }));
    await open();

    const html = document.body.innerHTML.toLowerCase();
    expect(html).not.toContain('adopt legacy');
    expect(html).not.toContain('activate legacy');
    expect(html).not.toContain('adopt-legacy');
    expect(html).not.toContain('activate-legacy');
  });

  it('never renders an internal identifier', async () => {
    arrange();
    await open();

    const html = document.body.innerHTML;
    for (const forbidden of [
      '_odoo_config', '_odoo_runtime_legacy', '_odoo_runtime_generic',
      'credential_ref', 'vault:secret',
    ]) {
      expect(html).not.toContain(forbidden);
    }
  });
});

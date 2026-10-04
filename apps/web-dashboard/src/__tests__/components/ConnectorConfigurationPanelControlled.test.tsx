import { describe, it, expect, vi, beforeEach } from 'vitest';
import { useState } from 'react';
import { render, screen, waitFor, fireEvent, configure } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ConnectorConfigurationPanel } from '@/components/ConnectorConfigurationPanel';
import * as api from '@/services/connectorConfigurationApi';
import type { ConfigurationResponse, ConfigurationSchemaResponse } from '@/types/connectorConfiguration';

/**
 * AF-2 — the generic configuration editor's optional CONTROLLED mode (open / onOpenChange / hideTrigger / intro), used
 * by the Add Connector workflow to open it for a just-created connector. The default, self-triggered mode is covered,
 * unchanged, by ConnectorConfigurationPanel.test.tsx.
 */

vi.mock('@/services/connectorConfigurationApi', async () => {
  const actual = await vi.importActual<typeof api>('@/services/connectorConfigurationApi');
  return { ...actual, fetchConfigurationSchema: vi.fn(), fetchConfiguration: vi.fn(), saveConfiguration: vi.fn() };
});

configure({ asyncUtilTimeout: 5000 });
vi.setConfig({ testTimeout: 20_000 });

const ID = 'c2000000-0000-4000-8000-000000000002';
const SECRET = 'controlled-mode-secret-456';

const schema: ConfigurationSchemaResponse = {
  connector_id: ID, source_system: 'zeta_system', schema_version: 1, configuration_schema_version: 1,
  adoption_state: 'unconfigured',
  fields: [{ key: 'client_secret', label: 'Client secret', type: 'String', required: true, secret: true, group: 'Auth', order: 1 }],
};
const configuration = {
  connector_id: ID, source_system: 'zeta_system', provider_schema_version: 1, configuration_schema_version: 1,
  configuration_revision: 0, verified_configuration_revision: null, configuration_verified: false,
  adoption_state: 'unconfigured', recovery_required: false, values: {}, secrets_status: 'available',
  secrets: [{ key: 'client_secret', configured: false }],
} as unknown as ConfigurationResponse;

beforeEach(() => {
  vi.mocked(api.fetchConfigurationSchema).mockReset().mockResolvedValue(schema);
  vi.mocked(api.fetchConfiguration).mockReset().mockResolvedValue({ configuration, etag: '"cfg-1:0"' });
  vi.mocked(api.saveConfiguration).mockReset();
});

function Host({ onOpenChange }: { onOpenChange?: (o: boolean) => void }) {
  const [open, setOpen] = useState(true);
  return (
    <FluentProvider theme={webLightTheme}>
      <button type="button" onClick={() => setOpen(true)}>reopen</button>
      <button type="button" onClick={() => setOpen(false)}>external close</button>
      <ConnectorConfigurationPanel
        connectorId={ID} open={open} hideTrigger intro="Created — configure it now."
        onOpenChange={o => { setOpen(o); onOpenChange?.(o); }}
      />
    </FluentProvider>
  );
}

describe('ConnectorConfigurationPanel — controlled mode', () => {
  it('opens without a Configure button, loads this connector once, and shows the caller intro', async () => {
    render(<Host />);
    expect(await screen.findByTestId('config-intro')).toHaveTextContent('Created — configure it now.');
    expect(screen.queryByTestId('configure-connector')).not.toBeInTheDocument();
    await waitFor(() => expect(api.fetchConfiguration).toHaveBeenCalledWith(ID));
    expect(api.fetchConfiguration).toHaveBeenCalledTimes(1);
    expect(api.fetchConfigurationSchema).toHaveBeenCalledWith(ID);
  });

  it('Close reports onOpenChange(false)', async () => {
    const onOpenChange = vi.fn();
    render(<Host onOpenChange={onOpenChange} />);
    await screen.findByTestId('secret-set-client_secret');
    await userEvent.setup().click(screen.getByRole('button', { name: 'Close', hidden: true }));
    expect(onOpenChange).toHaveBeenCalledWith(false);
    await waitFor(() => expect(screen.queryByRole('dialog', { hidden: true })).not.toBeInTheDocument());
  });

  it('a typed secret does not survive a close by the CONTROLLING caller', async () => {
    const user = userEvent.setup();
    render(<Host />);
    await user.click(await screen.findByTestId('secret-set-client_secret'));
    fireEvent.change(screen.getByTestId('secret-input-client_secret'), { target: { value: SECRET } });
    expect(screen.getByTestId('secret-input-client_secret')).toHaveValue(SECRET);

    fireEvent.click(screen.getByText('external close'));
    await waitFor(() => expect(screen.queryByRole('dialog', { hidden: true })).not.toBeInTheDocument());
    // The reload on reopen never settles, so it cannot re-initialize the drafts: whatever is shown is what the close left.
    vi.mocked(api.fetchConfigurationSchema).mockReturnValue(new Promise(() => undefined));
    vi.mocked(api.fetchConfiguration).mockReturnValue(new Promise(() => undefined));
    fireEvent.click(screen.getByText('reopen'));
    await screen.findByTestId('secret-set-client_secret');
    expect(screen.getByTestId('secret-set-client_secret')).toHaveTextContent('Set');
    expect(screen.queryByTestId('secret-input-client_secret')).not.toBeInTheDocument();
    expect(document.body.innerHTML).not.toContain(SECRET);
  });
});

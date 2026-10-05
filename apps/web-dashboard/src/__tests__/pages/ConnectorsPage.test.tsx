import { describe, it, expect, vi, beforeEach } from 'vitest';
import type { ReactNode } from 'react';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';
import { ConnectorsPage } from '@/pages/ConnectorsPage';
import { useConnectors } from '@/hooks/useConnectors';
import * as connectorsApi from '@/services/connectorsApi';
import * as executionApi from '@/services/connectorExecutionApi';
import * as readApi from '@/services/connectorReadApi';
import type { ConnectorSyncRun } from '@/types/connectorRead';

/**
 * Builds a history page envelope. C+1-D's history read returns a PAGE, not a bare array: the
 * generic route's `pagination.total` is null, so `has_more` is the only truth available about
 * whether more runs exist.
 */
const historyPage = (runs: ConnectorSyncRun[], hasMore = false) => ({
  runs, hasMore, cursor: hasMore ? 'next-cursor' : null,
});

// AF-1: the Add Connector type choice reads the server catalog; mocked so no request leaves the test.
vi.mock('@/services/connectorTypesApi', () => ({
  fetchConnectorTypes: vi.fn().mockResolvedValue([
    { source_system: 'catalog_type_one', display_name: 'Catalog Type One', connector_type: 'erp', capabilities: [],
      auth_methods: [], transport_modes: [], default_polling_interval_sec: null, declarable_event_types: [],
      required_event_types: [], initial_event_type_definitions: [],
      registration_defaults: { retry_policy: { max_retries: 0, backoff_strategy: 'linear', dlq_topic: '' },
        rate_limit_policy: { max_requests_per_minute: 1, burst_ceiling: 1 }, ues_mapping: {}, version: '1',
        backfill_supported: false, incremental_sync_supported: false } },
  ]),
}));

vi.mock('@/hooks/useConnectors', () => ({
  useConnectors: vi.fn(),
}));

// Odoo action/backfill/configure components read organization.id from context.
const TEST_ORG_ID = '00000000-0000-0000-0000-000000000001';
vi.mock('@/context/OrganizationContext', () => ({
  useOrganization: () => ({
    organization: {
      id:       TEST_ORG_ID,
      name:     'Integration Test Org',
      slug:     'org-integration-test-001',
      timezone: 'UTC',
      region:   'eu-west',
    },
    loading: false,
    error:   null,
  }),
  OrganizationProvider: ({ children }: { children: ReactNode }) => children,
}));

// These cases exercise the connector ACTIONS, which since D3D-C render only for a role authorized
// to use them. They were written when every authenticated user saw every control, so the identity
// they always implied is now stated explicitly: an admin. Their intent is unchanged - "an
// authorized user sees and can use these" - and the role-specific visibility rules have their own
// suite in ConnectorsPageRoles.test.tsx.
vi.mock('@/context/AuthContext', () => ({
  useAuth: () => ({
    status: 'authenticated',
    user: {
      userId: '10000000-0000-0000-0000-000000000001',
      organizationId: '00000000-0000-0000-0000-000000000001',
      role: 'admin',
      platformRole: null,
    },
    signIn: vi.fn(),
    completeMfaChallenge: vi.fn(),
    signOut: vi.fn(),
    endSessionAfterSecurityChange: vi.fn(),
    signOutWarning: null,
    sessionNotice: null,
  }),
  AuthProvider: ({ children }: { children: ReactNode }) => children,
}));

vi.mock('@/services/connectorExecutionApi', () => ({
  testConnectorConnection: vi.fn(),
  runConnectorDiscovery:   vi.fn(),
  syncConnectorNow:        vi.fn(),
  backfillConnector:       vi.fn(),
}));

vi.mock('@/services/connectorsApi', () => ({
  fetchConnectors:        vi.fn(),
  configureOdooConnector: vi.fn(),
  getOdooConfig:          vi.fn().mockResolvedValue(null),
  getOdooDiscoveryDetail: vi.fn().mockResolvedValue(null),
}));

// C+1-D: the two source-wide reads moved to the connector-id-addressed generic read client.
vi.mock('@/services/connectorReadApi', () => ({
  getConnectorSyncHistory: vi.fn(),
  getConnectorDiscovery:   vi.fn().mockResolvedValue(null),
  // AF-4: the generic row's per-connector capability read. Unset by default, so a non-Odoo row in an older test
  // simply fails closed; the AF-4 cases below give it explicit answers.
  getConnectorCapabilities: vi.fn(),
}));

const minimalTheme = createLightTheme({
  10: '#fff', 20: '#fff', 30: '#fff', 40: '#fff', 50: '#fff',
  60: '#fff', 70: '#fff', 80: '#3478F6', 90: '#fff', 100: '#fff',
  110: '#fff', 120: '#fff', 130: '#fff', 140: '#fff', 150: '#fff', 160: '#fff',
});

function renderPage() {
  return render(
    <FluentProvider theme={minimalTheme}>
      <MemoryRouter>
        <ConnectorsPage />
      </MemoryRouter>
    </FluentProvider>,
  );
}

const mockReload = vi.fn();

const mockConnector = {
  connector_id: '11111111-0000-0000-0000-000000000001',
  organization_id: 'org-test',
  connector_type: 'erp',
  source_system: 'odoo',
  auth_method: 'api_key',
  transport_mode: 'polling',
  polling_interval_sec: 300,
  version: '1.0.0',
  enabled: true,
  backfill_supported: true,
  incremental_sync_supported: true,
  data_retention_policy: '7d',
  sync_log_retention_days: 30,
  created_at: '2026-06-10T00:00:00Z',
  updated_at: '2026-06-10T00:00:00Z',
  health: {
    health_status: 'healthy',
    last_successful_sync_at: '2026-06-11T10:00:00Z',
    last_error: null,
    events_ingested_today: 42,
    records_fetched_today: 0,
    duplicates_skipped_today: 0,
    consecutive_failures: 0,
  },
};

const mockRun = {
  sync_run_id: 'aaa-001',
  connector_id: '11111111-0000-0000-0000-000000000001',
  organization_id: 'org-test',
  mode: 'mock',
  trigger: 'manual',
  started_at: '2026-06-12T10:00:00Z',
  finished_at: '2026-06-12T10:00:05Z',
  status: 'success',
  records_fetched: 3,
  events_dispatched: 3,
  duplicates_skipped: 0,
  failed_records: 0,
  error_message: null,
};

// ── generic execution result builders ────────────────────────────────────────
// Execution moved to connector-id addressed routes in the D5-B2 correction, and the generic
// envelope replaced the Odoo-specific payloads: `status` instead of `success`, `events_published`
// instead of `events_dispatched`, and no `mock_mode` (mock mode was retired with D5).
const CONNECTOR_A = '11111111-0000-0000-0000-000000000001';

function execEnvelope(operation: string, status = 'succeeded', message: string | null = null) {
  return {
    connector_id: CONNECTOR_A,
    source_system: 'odoo',
    operation,
    status,
    started_at: new Date().toISOString(),
    completed_at: new Date().toISOString(),
    message,
    warnings: [] as string[],
  };
}

const testResult = (o: Record<string, unknown> = {}) =>
  ({ ...execEnvelope('test_connection'), source_version: 'saas~19.3+e', ...o }) as never;

const backfillResult = (o: Record<string, unknown> = {}) =>
  ({
    ...execEnvelope('backfill', 'skipped'),
    mode: 'rebuild_missing',
    dry_run: true,
    records_scanned: 0,
    events_missing: 0,
    events_published: 0,
    events_already_present: 0,
    failed_records: 0,
    item_results: [] as Array<Record<string, unknown>>,
    ...o,
  }) as never;

const itemResult = (o: Record<string, unknown> = {}) => ({
  key: 'sale.order',
  status: 'skipped',
  records_scanned: 0,
  events_missing: 0,
  events_published: 0,
  events_already_present: 0,
  failed_records: 0,
  detected_from: null,
  error: null,
  ...o,
});

const syncResult = (o: Record<string, unknown> = {}) =>
  ({
    ...execEnvelope('sync'),
    run_id: 'run-001',
    records_fetched: 0,
    events_published: 0,
    duplicates_skipped: 0,
    failed_records: 0,
    ...o,
  }) as never;

beforeEach(() => {
  vi.mocked(useConnectors).mockReset();
  vi.mocked(executionApi.testConnectorConnection).mockReset();
  vi.mocked(executionApi.syncConnectorNow).mockReset();
  vi.mocked(readApi.getConnectorSyncHistory).mockReset();
  vi.mocked(readApi.getConnectorSyncHistory).mockResolvedValue(historyPage([]));
  // Reset the C+1-D read spies too: the cutover suites below install per-test implementations
  // (mockImplementation / mockRejectedValue) that would otherwise leak into later cases.
  vi.mocked(readApi.getConnectorDiscovery).mockReset();
  vi.mocked(readApi.getConnectorDiscovery).mockResolvedValue(null);
  vi.mocked(connectorsApi.getOdooDiscoveryDetail).mockReset();
  vi.mocked(connectorsApi.getOdooDiscoveryDetail).mockResolvedValue(null);
  vi.mocked(executionApi.runConnectorDiscovery).mockReset();
  vi.mocked(executionApi.backfillConnector).mockResolvedValue(backfillResult());
  mockReload.mockReset();
});

// ── Loading state ──────────────────────────────────────────────────────────

it('shows loading spinner while fetching', () => {
  vi.mocked(useConnectors).mockReturnValue({ connectors: [], loading: true, error: null, reload: mockReload });
  renderPage();
  expect(screen.getByTestId('connectors-loading')).toBeInTheDocument();
});

it('does not show table while loading', () => {
  vi.mocked(useConnectors).mockReturnValue({ connectors: [], loading: true, error: null, reload: mockReload });
  renderPage();
  expect(screen.queryByTestId('connectors-table')).not.toBeInTheDocument();
});

// ── Error state ────────────────────────────────────────────────────────────

it('shows error banner on API failure', () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [], loading: false, error: 'Connection refused', reload: mockReload,
  });
  renderPage();
  expect(screen.getByTestId('connectors-error')).toBeInTheDocument();
  expect(screen.getByText(/Connection refused/)).toBeInTheDocument();
});

it('error banner has alert role', () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [], loading: false, error: 'Network error', reload: mockReload,
  });
  renderPage();
  expect(screen.getByRole('alert')).toBeInTheDocument();
});

// ── Empty state ────────────────────────────────────────────────────────────

it('shows empty state when no connectors and no error', () => {
  vi.mocked(useConnectors).mockReturnValue({ connectors: [], loading: false, error: null, reload: mockReload });
  renderPage();
  expect(screen.getByText(/no connectors configured yet/i)).toBeInTheDocument();
});

it('empty state includes Add Connector call-to-action', () => {
  vi.mocked(useConnectors).mockReturnValue({ connectors: [], loading: false, error: null, reload: mockReload });
  renderPage();
  expect(screen.getAllByText('Add Connector').length).toBeGreaterThanOrEqual(1);
});

// ── Loaded state ───────────────────────────────────────────────────────────

it('renders connector table when connectors are loaded', () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  renderPage();
  expect(screen.getByTestId('connectors-table')).toBeInTheDocument();
});

it('renders the connector source_system as title-cased label', () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  renderPage();
  expect(screen.getByText('Odoo')).toBeInTheDocument();
});

it('renders the connector type badge', () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  renderPage();
  expect(screen.getByText('erp')).toBeInTheDocument();
});

it('renders health status for each connector', () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  renderPage();
  expect(screen.getByText('Healthy')).toBeInTheDocument();
});

/**
 * The cell used to render Configured / Not configured / Mock mode from
 * `credentials_configured`. D5 removed that field: it reported that a credential REFERENCE string
 * existed, which the server now derives at registration, so it was true for every connector from
 * birth whether or not a secret had ever been stored. The list route cannot answer the real
 * question without a credential-store read per row, so the cell now says only where the answer
 * lives.
 */
it('renders the credentials cell without claiming to know the secret state', () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  renderPage();

  expect(screen.getByTestId('cred-unknown')).toBeInTheDocument();
  expect(screen.queryByTestId('cred-yes')).toBeNull();
  expect(screen.queryByTestId('cred-no')).toBeNull();
  expect(screen.queryByTestId('cred-mock')).toBeNull();
});

it('does not render credential_ref value anywhere in the page', () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  const { container } = renderPage();
  expect(container.innerHTML).not.toContain('vault:');
  expect(container.innerHTML).not.toContain('credential_ref');
});

it('renders multiple connectors', async () => {
  const connectorB = { ...mockConnector, connector_id: '22222222-0000-0000-0000-000000000002', source_system: 'sap' };
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector, connectorB], loading: false, error: null, reload: mockReload,
  });
  renderPage();
  await waitFor(() => {
    expect(screen.getByText('Odoo')).toBeInTheDocument();
    expect(screen.getByText('Sap')).toBeInTheDocument();
  });
});

it('shows the page title Connectors', () => {
  vi.mocked(useConnectors).mockReturnValue({ connectors: [], loading: false, error: null, reload: mockReload });
  renderPage();
  expect(screen.getAllByText('Connectors').length).toBeGreaterThanOrEqual(1);
});

// ── Odoo action buttons ────────────────────────────────────────────────────

it('renders the configuration trigger for a connector', () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  renderPage();
  expect(screen.getByTestId('configure-connector')).toBeInTheDocument();
});

it('renders Test Connection button for Odoo connector', () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  renderPage();
  expect(screen.getByTestId('odoo-test-btn')).toBeInTheDocument();
});

it('renders Sync Now button for Odoo connector', () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  renderPage();
  expect(screen.getByTestId('odoo-sync-btn')).toBeInTheDocument();
});

it('does not render Odoo action buttons for non-Odoo connectors', () => {
  const sapConnector = { ...mockConnector, connector_id: '22222222-0000-0000-0000-000000000002', source_system: 'sap' };
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [sapConnector], loading: false, error: null, reload: mockReload,
  });
  renderPage();
  expect(screen.queryByTestId('odoo-test-btn')).not.toBeInTheDocument();
  expect(screen.queryByTestId('odoo-sync-btn')).not.toBeInTheDocument();
});

it('shows success feedback after successful test connection', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(executionApi.testConnectorConnection).mockResolvedValue(testResult({ message: 'Connection healthy' }));

  renderPage();
  await userEvent.click(screen.getByTestId('odoo-test-btn'));

  await waitFor(() => {
    expect(screen.getByTestId('odoo-feedback')).toBeInTheDocument();
  });
});

/**
 * VERIFICATION STATE IS NOT INFERRED FROM `succeeded`.
 *
 * The same status is returned for a legacy-owned connector and for the local-development mock,
 * neither of which certifies anything. So the UI refetches and lets the configuration endpoint say
 * what is verified, rather than claiming it from a connectivity result.
 */
it('refetches connector state after a successful test connection', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(executionApi.testConnectorConnection).mockResolvedValue(testResult({}));

  renderPage();
  await userEvent.click(screen.getByTestId('odoo-test-btn'));

  await waitFor(() => expect(mockReload).toHaveBeenCalled());
});

it('renders test-connection warnings, including the local-development mock notice', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(executionApi.testConnectorConnection).mockResolvedValue(testResult({
    message: '[LOCAL DEV MOCK] No API key configured.',
    warnings: ['Connector is running in mock mode - this result does not prove connectivity.'],
  }));

  renderPage();
  await userEvent.click(screen.getByTestId('odoo-test-btn'));

  await waitFor(() => {
    expect(screen.getByTestId('odoo-test-warnings')).toBeInTheDocument();
    expect(screen.getByText(/mock mode/)).toBeInTheDocument();
  });
});

/**
 * THE STATUS THIS SLICE MADE REACHABLE.
 *
 * Before the frontend correction this rendered as "Connection failed" in an error state — a red
 * banner on a connector whose connection is fine. The source answered; only the certification was
 * discarded, and the operator needs to see exactly that.
 */
it('renders partially_succeeded as a caveat, never as a connection failure', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(executionApi.testConnectorConnection).mockResolvedValue(testResult({
    status: 'partially_succeeded',
    message: 'Connected using XML-RPC',
    warnings: ['The connection test succeeded, but the configuration changed while the test was '
      + 'running, so this result does not certify the current configuration. Test again.'],
  }));

  renderPage();
  await userEvent.click(screen.getByTestId('odoo-test-btn'));

  await waitFor(() => {
    expect(screen.getByTestId('odoo-feedback')).toBeInTheDocument();
  });

  // Truthful: the connection is healthy, and the caveat is shown rather than a fabricated failure.
  expect(screen.getByText(/Connection healthy/)).toBeInTheDocument();
  expect(screen.queryByText(/Connection failed/)).not.toBeInTheDocument();
  expect(screen.getByTestId('odoo-test-warnings')).toBeInTheDocument();
  expect(screen.getByText(/does not certify the current configuration/)).toBeInTheDocument();

  // The row moved underneath the test, so what is displayed is stale either way.
  await waitFor(() => expect(mockReload).toHaveBeenCalled());
});

it('shows error feedback when test connection fails', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(executionApi.testConnectorConnection).mockResolvedValue(testResult({ status: 'failed', message: 'Cannot reach Odoo' }));

  renderPage();
  await userEvent.click(screen.getByTestId('odoo-test-btn'));

  await waitFor(() => {
    expect(screen.getByTestId('odoo-feedback')).toBeInTheDocument();
    expect(screen.getByText(/Cannot reach Odoo/)).toBeInTheDocument();
  });

  // A failed test changes no configuration state, so it must not trigger a refetch storm.
  expect(mockReload).not.toHaveBeenCalled();
});

it('calls reload after successful sync', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(executionApi.syncConnectorNow).mockResolvedValue(syncResult({ events_published: 3 }));

  renderPage();
  await userEvent.click(screen.getByTestId('odoo-sync-btn'));

  await waitFor(() => {
    expect(mockReload).toHaveBeenCalled();
  });
});

it('shows sync feedback after successful sync', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(executionApi.syncConnectorNow).mockResolvedValue(syncResult({ events_published: 3 }));

  renderPage();
  await userEvent.click(screen.getByTestId('odoo-sync-btn'));

  await waitFor(() => {
    expect(screen.getByTestId('odoo-feedback')).toBeInTheDocument();
    // "published", not "dispatched": the generic envelope names the field events_published.
    expect(screen.getByText(/3 published/)).toBeInTheDocument();
  });
});

it('shows records_fetched and events_published in sync feedback', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(executionApi.syncConnectorNow).mockResolvedValue(syncResult({ events_published: 2, records_fetched: 2 }));

  renderPage();
  await userEvent.click(screen.getByTestId('odoo-sync-btn'));

  await waitFor(() => {
    expect(screen.getByTestId('odoo-feedback')).toBeInTheDocument();
    expect(screen.getByText(/2 record/)).toBeInTheDocument();
    expect(screen.getByText(/2 published/)).toBeInTheDocument();
    // No "[... mode]" suffix any more: the generic sync response carries no sync_mode, and mock
    // mode was retired with D5. Reporting a mode the server never sent would be invention.
    expect(screen.queryByText(/mock mode|real mode/)).toBeNull();
  });
});

it('shows failed_records count when some records failed', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(executionApi.syncConnectorNow).mockResolvedValue(syncResult({
    status: 'partially_succeeded', events_published: 1, records_fetched: 2, failed_records: 1,
  }));

  renderPage();
  await userEvent.click(screen.getByTestId('odoo-sync-btn'));

  await waitFor(() => {
    expect(screen.getByTestId('odoo-feedback')).toBeInTheDocument();
    expect(screen.getByText(/1 failed/)).toBeInTheDocument();
  });
});

// ── Sync Now: idempotency / duplicates_skipped ─────────────────────────────

it('shows duplicates_skipped in feedback when dedup occurred', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(executionApi.syncConnectorNow).mockResolvedValue(syncResult({
    run_id: 'run-002', records_fetched: 3, duplicates_skipped: 3,
  }));

  renderPage();
  await userEvent.click(screen.getByTestId('odoo-sync-btn'));

  await waitFor(() => {
    expect(screen.getByTestId('odoo-feedback')).toBeInTheDocument();
    expect(screen.getByText(/3 skipped/)).toBeInTheDocument();
  });
});

it('Sync Now button is disabled while syncing to prevent double-click', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });

  let resolveSync!: (v: never) => void;
  vi.mocked(executionApi.syncConnectorNow).mockReturnValue(
    new Promise<never>(res => { resolveSync = res; }),
  );

  renderPage();
  const btn = screen.getByTestId('odoo-sync-btn');
  await userEvent.click(btn);

  expect(btn).toBeDisabled();

  resolveSync(syncResult({ run_id: 'run-003' }));
});

// ── Sync History panel ─────────────────────────────────────────────────────

it('does not render sync history panel when history is empty', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(readApi.getConnectorSyncHistory).mockResolvedValue(historyPage([]));
  vi.mocked(executionApi.backfillConnector).mockResolvedValue(backfillResult());

  renderPage();
  await waitFor(() => {
    expect(screen.queryByTestId('sync-history-panel')).not.toBeInTheDocument();
  });
});

it('renders sync history panel when history has runs', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(readApi.getConnectorSyncHistory).mockResolvedValue(historyPage([mockRun]));

  renderPage();
  await waitFor(() => expect(screen.getByTestId('history-cue')).toBeInTheDocument());
  await userEvent.click(screen.getByTestId('history-cue'));
  await waitFor(() => {
    expect(screen.getByTestId('sync-history-panel')).toBeInTheDocument();
    expect(screen.getByTestId('sync-history-row')).toBeInTheDocument();
  });
});

it('shows skipped count in history row when duplicates_skipped > 0', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(readApi.getConnectorSyncHistory).mockResolvedValue(historyPage([
    { ...mockRun, sync_run_id: 'bbb-002', duplicates_skipped: 3, events_dispatched: 0 },
  ]));

  renderPage();
  await waitFor(() => expect(screen.getByTestId('history-cue')).toBeInTheDocument());
  await userEvent.click(screen.getByTestId('history-cue'));
  await waitFor(() => {
    expect(screen.getByTestId('history-skipped')).toBeInTheDocument();
  });
});

it('history is fetched on component mount', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });

  renderPage();
  await waitFor(() => {
    expect(vi.mocked(readApi.getConnectorSyncHistory)).toHaveBeenCalled();
  });
});

it('history is fetched again after sync completes', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(executionApi.syncConnectorNow).mockResolvedValue(syncResult({
    run_id: 'run-004', events_published: 3, records_fetched: 3,
  }));

  renderPage();
  await userEvent.click(screen.getByTestId('odoo-sync-btn'));

  await waitFor(() => {
    expect(vi.mocked(readApi.getConnectorSyncHistory).mock.calls.length).toBeGreaterThanOrEqual(2);
  });
});

// ── History summary cue ───────────────────────────────────────────────────

it('renders history cue when history has runs', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(readApi.getConnectorSyncHistory).mockResolvedValue(historyPage([mockRun]));

  renderPage();
  await waitFor(() => {
    expect(screen.getByTestId('history-cue')).toBeInTheDocument();
  });
});

it('does not render history cue when history is empty', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(readApi.getConnectorSyncHistory).mockResolvedValue(historyPage([]));
  vi.mocked(executionApi.backfillConnector).mockResolvedValue(backfillResult());

  renderPage();
  await waitFor(() => {
    expect(screen.queryByTestId('history-cue')).not.toBeInTheDocument();
  });
});

it('history cue shows run count', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(readApi.getConnectorSyncHistory).mockResolvedValue(historyPage([mockRun, { ...mockRun, sync_run_id: 'bbb-002' }]));

  renderPage();
  await waitFor(() => {
    expect(screen.getByTestId('history-cue')).toHaveTextContent('2 sync runs');
  });
});

// ── Sync history: compact table columns ───────────────────────────────────

it('renders compact history table with column headers', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(readApi.getConnectorSyncHistory).mockResolvedValue(historyPage([mockRun]));

  renderPage();
  await waitFor(() => expect(screen.getByTestId('history-cue')).toBeInTheDocument());
  await userEvent.click(screen.getByTestId('history-cue'));
  await waitFor(() => {
    expect(screen.getByTestId('sync-history-panel')).toBeInTheDocument();
    expect(screen.getByText(/fetched/i)).toBeInTheDocument();
    expect(screen.getByText(/dispatched/i)).toBeInTheDocument();
  });
});

it('history row shows record counts from run data', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(readApi.getConnectorSyncHistory).mockResolvedValue(historyPage([mockRun]));

  renderPage();
  await waitFor(() => expect(screen.getByTestId('history-cue')).toBeInTheDocument());
  await userEvent.click(screen.getByTestId('history-cue'));
  await waitFor(() => {
    const row = screen.getByTestId('sync-history-row');
    expect(row).toHaveTextContent('3'); // records_fetched = 3
  });
});

// ── Sync run inline detail (inside history drawer) ────────────────────────

describe('Sync run detail drawer', () => {
  async function openDrawerAndGetRow(history = [mockRun]) {
    vi.mocked(readApi.getConnectorSyncHistory).mockResolvedValue(historyPage(history));
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [mockConnector], loading: false, error: null, reload: mockReload,
    });
    renderPage();
    await waitFor(() => expect(screen.getByTestId('history-cue')).toBeInTheDocument());
    await userEvent.click(screen.getByTestId('history-cue'));
    await waitFor(() => expect(screen.getByTestId('sync-history-row')).toBeInTheDocument());
  }

  it('drawer is not visible before any history row is clicked', async () => {
    await openDrawerAndGetRow();
    expect(screen.queryByTestId('sync-run-summary')).not.toBeInTheDocument();
  });

  it('clicking a history row opens the detail drawer', async () => {
    await openDrawerAndGetRow();
    await userEvent.click(screen.getByTestId('sync-history-row'));
    await waitFor(() => {
      expect(screen.getByTestId('sync-run-summary')).toBeInTheDocument();
    });
  });

  it('detail drawer shows sync_run_id', async () => {
    await openDrawerAndGetRow();
    await userEvent.click(screen.getByTestId('sync-history-row'));
    await waitFor(() => {
      expect(screen.getByText('aaa-001')).toBeInTheDocument();
    });
  });

  it('detail drawer shows mode and status', async () => {
    await openDrawerAndGetRow();
    await userEvent.click(screen.getByTestId('sync-history-row'));
    await waitFor(() => {
      const allMock = screen.getAllByText('mock');
      expect(allMock.length).toBeGreaterThanOrEqual(1);
      expect(screen.getByText('success')).toBeInTheDocument();
    });
  });

  it('detail drawer shows records_fetched and events_dispatched', async () => {
    await openDrawerAndGetRow();
    await userEvent.click(screen.getByTestId('sync-history-row'));
    await waitFor(() => {
      expect(screen.getByText('Records Fetched')).toBeInTheDocument();
      expect(screen.getByText('Events Dispatched')).toBeInTheDocument();
    });
  });

  it('detail drawer shows duplicates_skipped label', async () => {
    await openDrawerAndGetRow([{ ...mockRun, duplicates_skipped: 3, events_dispatched: 0 }]);
    await userEvent.click(screen.getByTestId('sync-history-row'));
    await waitFor(() => {
      expect(screen.getByText('Duplicates Skipped')).toBeInTheDocument();
    });
  });

  it('detail drawer closes when X button is clicked', async () => {
    await openDrawerAndGetRow();
    await userEvent.click(screen.getByTestId('sync-history-row'));
    await waitFor(() => expect(screen.getByTestId('sync-run-summary')).toBeInTheDocument());

    const closeBtn = screen.getByRole('button', { name: /close panel/i });
    await userEvent.click(closeBtn);

    // After close, inline detail is removed from DOM
    await waitFor(() => {
      expect(screen.queryByTestId('sync-run-summary')).not.toBeInTheDocument();
    });
  });

  it('selected history row has data-selected attribute', async () => {
    await openDrawerAndGetRow();
    const row = screen.getByTestId('sync-history-row');
    expect(row).not.toHaveAttribute('data-selected');

    await userEvent.click(row);
    await waitFor(() => {
      expect(screen.getByTestId('sync-history-row')).toHaveAttribute('data-selected', 'true');
    });
  });
});

// ── Trigger column in sync history drawer ────────────────────────────────────

describe('Trigger column in sync history', () => {
  async function openDrawer(history = [mockRun]) {
    vi.mocked(readApi.getConnectorSyncHistory).mockResolvedValue(historyPage(history));
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [mockConnector], loading: false, error: null, reload: mockReload,
    });
    renderPage();
    await waitFor(() => expect(screen.getByTestId('history-cue')).toBeInTheDocument());
    await userEvent.click(screen.getByTestId('history-cue'));
    await waitFor(() => expect(screen.getByTestId('sync-history-row')).toBeInTheDocument());
  }

  it('shows Trigger column header in history table', async () => {
    await openDrawer();
    expect(screen.getByText(/trigger/i)).toBeInTheDocument();
  });

  it('shows Manual badge for manual trigger', async () => {
    await openDrawer([{ ...mockRun, trigger: 'manual' }]);
    expect(screen.getByTestId('trigger-manual')).toBeInTheDocument();
  });

  it('shows Auto badge for scheduled trigger', async () => {
    await openDrawer([{ ...mockRun, trigger: 'scheduled' }]);
    expect(screen.getByTestId('trigger-scheduled')).toBeInTheDocument();
  });

  it('detail section shows trigger value', async () => {
    await openDrawer([{ ...mockRun, trigger: 'scheduled' }]);
    await userEvent.click(screen.getByTestId('sync-history-row'));
    await waitFor(() => {
      // 'Trigger' appears in both column header and detail label when row is expanded
      expect(screen.getAllByText('Trigger').length).toBeGreaterThanOrEqual(1);
      expect(screen.getByText('scheduled')).toBeInTheDocument();
    });
  });
});

// ── Credentials / mock mode ────────────────────────────────────────────────

/**
 * SUPERSEDED IN D5-B2.
 *
 * "Credentials display" asserted cred-yes / cred-no / cred-mock, all driven by
 * `credentials_configured` — a field REMOVED from the connector response because it meant "a
 * credential reference string exists", which the server now derives at registration and is
 * therefore true for every connector. The list route cannot answer the honest question without one
 * Vault read per row, so the cell no longer claims to know.
 *
 * "Configure panel API key persistence" exercised OdooConfigurePanel, which is deleted. The
 * property it protected — an existing secret is retained when the field is left blank — is now the
 * explicit Retain action, covered directly in ConnectorConfigurationPanel.test.tsx.
 */
describe('Credentials display', () => {
  it('no longer claims to know whether a credential is stored', () => {
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [mockConnector], loading: false, error: null, reload: mockReload,
    });
    renderPage();

    expect(screen.getByTestId('cred-unknown')).toBeInTheDocument();
    expect(screen.queryByTestId('cred-yes')).toBeNull();
    expect(screen.queryByTestId('cred-no')).toBeNull();
    expect(screen.queryByTestId('cred-mock')).toBeNull();
  });
});


describe('Connector events_today metrics', () => {
  it('renders events_ingested_today as the Events Today count', () => {
    const connector = {
      ...mockConnector,
      health: { ...mockConnector.health, events_ingested_today: 7 },
    };
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [connector], loading: false, error: null, reload: mockReload,
    });
    renderPage();
    expect(screen.getByTestId('events-today-count')).toHaveTextContent('7');
  });

  it('shows zero when events_ingested_today is 0', () => {
    const connector = {
      ...mockConnector,
      health: { ...mockConnector.health, events_ingested_today: 0 },
    };
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [connector], loading: false, error: null, reload: mockReload,
    });
    renderPage();
    expect(screen.getByTestId('events-today-count')).toHaveTextContent('0');
  });

  it('does not show sync activity sub-text when fetched and skipped are both 0', () => {
    const connector = {
      ...mockConnector,
      health: {
        ...mockConnector.health,
        events_ingested_today: 0,
        records_fetched_today: 0,
        duplicates_skipped_today: 0,
      },
    };
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [connector], loading: false, error: null, reload: mockReload,
    });
    renderPage();
    expect(screen.queryByTestId('sync-activity-today')).not.toBeInTheDocument();
  });

  it('shows fetched and skipped sub-text separately from events_ingested_today', () => {
    const connector = {
      ...mockConnector,
      health: {
        ...mockConnector.health,
        events_ingested_today: 3,
        records_fetched_today: 32,
        duplicates_skipped_today: 29,
      },
    };
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [connector], loading: false, error: null, reload: mockReload,
    });
    renderPage();
    // Main count = actual stored events
    expect(screen.getByTestId('events-today-count')).toHaveTextContent('3');
    // Sub-text shows fetched and skipped separately
    const subText = screen.getByTestId('sync-activity-today');
    expect(subText).toHaveTextContent('32 fetched');
    expect(subText).toHaveTextContent('29 skipped');
  });

  it('skipped records do NOT appear as the events_ingested_today value', () => {
    const connector = {
      ...mockConnector,
      health: {
        ...mockConnector.health,
        events_ingested_today: 0,
        records_fetched_today: 15,
        duplicates_skipped_today: 15,
      },
    };
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [connector], loading: false, error: null, reload: mockReload,
    });
    renderPage();
    // The primary count must be 0, not 15
    expect(screen.getByTestId('events-today-count')).toHaveTextContent('0');
  });
});

// ── Backfill / Rebuild Events ─────────────────────────────────────────────────

describe('Rebuild Events button and drawer', () => {
  beforeEach(() => {
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [mockConnector], loading: false, error: null, reload: mockReload,
    });
  });

  it('renders Rebuild Events button in Odoo action row', () => {
    renderPage();
    expect(screen.getByTestId('odoo-backfill-btn')).toBeInTheDocument();
  });

  it('clicking Rebuild Events opens the backfill drawer', async () => {
    renderPage();
    await userEvent.click(screen.getByTestId('odoo-backfill-btn'));
    await waitFor(() => {
      expect(screen.getByTestId('backfill-panel')).toBeInTheDocument();
    });
  });

  it('backfill drawer shows mode selector with three options', async () => {
    renderPage();
    await userEvent.click(screen.getByTestId('odoo-backfill-btn'));
    await waitFor(() => {
      expect(screen.getByTestId('backfill-mode-rebuild')).toBeInTheDocument();
      expect(screen.getByTestId('backfill-mode-force')).toBeInTheDocument();
      expect(screen.getByTestId('backfill-mode-reset')).toBeInTheDocument();
    });
  });

  it('dry run checkbox is checked by default', async () => {
    renderPage();
    await userEvent.click(screen.getByTestId('odoo-backfill-btn'));
    await waitFor(() => {
      const checkbox = screen.getByTestId('backfill-dry-run');
      expect(checkbox).toBeInTheDocument();
    });
  });

  it('run button shows "Preview" when dry_run is enabled', async () => {
    renderPage();
    await userEvent.click(screen.getByTestId('odoo-backfill-btn'));
    await waitFor(() => {
      expect(screen.getByTestId('backfill-run-btn')).toHaveTextContent('Preview');
    });
  });

  it('run button shows "Rebuild Events" when dry_run is unchecked', async () => {
    renderPage();
    await userEvent.click(screen.getByTestId('odoo-backfill-btn'));
    await waitFor(() => expect(screen.getByTestId('backfill-dry-run')).toBeInTheDocument());
    await userEvent.click(screen.getByTestId('backfill-dry-run'));
    expect(screen.getByTestId('backfill-run-btn')).toHaveTextContent('Rebuild Events');
  });

  it('clicking Preview calls backfillConnector and shows result', async () => {
    vi.mocked(executionApi.backfillConnector).mockResolvedValue(backfillResult({
      item_results: [itemResult({
        key: 'sale.order', records_scanned: 5, events_missing: 2, events_already_present: 3,
      })],
      records_scanned: 5, events_missing: 2, events_already_present: 3,
    }));

    renderPage();
    await userEvent.click(screen.getByTestId('odoo-backfill-btn'));
    await waitFor(() => expect(screen.getByTestId('backfill-run-btn')).toBeInTheDocument());
    await userEvent.click(screen.getByTestId('backfill-run-btn'));

    await waitFor(() => {
      expect(screen.getByTestId('backfill-result')).toBeInTheDocument();
    });
  });

  it('shows per-model result rows after successful backfill', async () => {
    vi.mocked(executionApi.backfillConnector).mockResolvedValue(backfillResult({
      item_results: [itemResult({
        key: 'sale.order', records_scanned: 5, events_missing: 2, events_already_present: 3,
      })],
      records_scanned: 5, events_missing: 2, events_already_present: 3,
    }));

    renderPage();
    await userEvent.click(screen.getByTestId('odoo-backfill-btn'));
    await waitFor(() => expect(screen.getByTestId('backfill-dry-run')).toBeInTheDocument());
    await userEvent.click(screen.getByTestId('backfill-dry-run')); // uncheck dry run
    await userEvent.click(screen.getByTestId('backfill-run-btn'));

    await waitFor(() => {
      expect(screen.getAllByTestId('backfill-model-row').length).toBeGreaterThan(0);
    });
  });

  it('shows error message when backfill API call fails', async () => {
    vi.mocked(executionApi.backfillConnector).mockRejectedValue(
      new Error('Odoo connector is not configured with credentials.'),
    );

    renderPage();
    await userEvent.click(screen.getByTestId('odoo-backfill-btn'));
    await waitFor(() => expect(screen.getByTestId('backfill-run-btn')).toBeInTheDocument());
    await userEvent.click(screen.getByTestId('backfill-run-btn'));

    await waitFor(() => {
      expect(screen.getByTestId('backfill-error')).toBeInTheDocument();
      expect(screen.getByText(/not configured/)).toBeInTheDocument();
    });
  });

  it('shows warning banner when reset_sync_state mode is selected', async () => {
    renderPage();
    await userEvent.click(screen.getByTestId('odoo-backfill-btn'));
    await waitFor(() => expect(screen.getByTestId('backfill-mode-reset')).toBeInTheDocument());
    await userEvent.click(screen.getByTestId('backfill-mode-reset'));
    await waitFor(() => {
      expect(screen.getByTestId('backfill-mode-warning')).toBeInTheDocument();
    });
  });

  it('reset_sync_state run button is disabled until confirmation is checked', async () => {
    renderPage();
    await userEvent.click(screen.getByTestId('odoo-backfill-btn'));
    await waitFor(() => expect(screen.getByTestId('backfill-mode-reset')).toBeInTheDocument());
    await userEvent.click(screen.getByTestId('backfill-mode-reset'));

    await waitFor(() => expect(screen.getByTestId('backfill-confirm-reset')).toBeInTheDocument());
    // Disabled until the user acknowledges the destructive action.
    expect(screen.getByTestId('backfill-run-btn')).toBeDisabled();

    await userEvent.click(screen.getByTestId('backfill-confirm-reset'));
    expect(screen.getByTestId('backfill-run-btn')).not.toBeDisabled();
  });

  it('refreshes connector data after a successful non-dry-run backfill', async () => {
    vi.mocked(executionApi.backfillConnector).mockResolvedValue(backfillResult({
      status: 'succeeded', dry_run: false, events_published: 2,
    }));

    renderPage();
    await userEvent.click(screen.getByTestId('odoo-backfill-btn'));
    await waitFor(() => expect(screen.getByTestId('backfill-dry-run')).toBeInTheDocument());
    await userEvent.click(screen.getByTestId('backfill-dry-run')); // uncheck → real run
    await userEvent.click(screen.getByTestId('backfill-run-btn'));

    await waitFor(() => expect(mockReload).toHaveBeenCalled());
    // No tenant argument: the org comes from the access token, not the caller.
    // Connector-id FIRST: a backfill is aimed at an instance, never at a source system.
    expect(executionApi.backfillConnector).toHaveBeenCalledWith(
      mockConnector.connector_id,
      expect.objectContaining({ dry_run: false }),
    );
  });

  it('does not refresh connector data on a dry-run preview', async () => {
    vi.mocked(executionApi.backfillConnector).mockResolvedValue(backfillResult());

    renderPage();
    await userEvent.click(screen.getByTestId('odoo-backfill-btn'));
    await waitFor(() => expect(screen.getByTestId('backfill-run-btn')).toBeInTheDocument());
    await userEvent.click(screen.getByTestId('backfill-run-btn')); // dry-run is on by default

    await waitFor(() => expect(screen.getByTestId('backfill-result')).toBeInTheDocument());
    expect(mockReload).not.toHaveBeenCalled();
  });
});

// ── Unconfigured-connector action safety ─────────────────────────

describe('Unconfigured Odoo connector safety', () => {
  /**
   * SUPERSEDED IN D5-B2. Two tests here asserted the mock-mode hint and the live actions it
   * disabled, both driven by `credentials_configured` — a removed field, for a mock execution mode
   * D5 retired. The page no longer pre-disables live actions on a guess about credentials, so
   * there is no rendered state left for them to assert.
   *
   * What replaced them is enforced elsewhere, deliberately closer to the decision:
   *   - whether a secret is actually stored     → connectorConfigurationState.test.ts
   *                                               ('authoritative secret state')
   *   - what the UI may offer per ownership     → ConnectorConfigurationPanel.test.tsx
   *                                               ('ownership states')
   *   - why an operation was refused            → blockedReasonMessage, same state suite
   *   - role-hidden vs state-disabled           → ConnectorsPageRoles.test.tsx
   *
   * The action-row explanation below is unrelated to credential state and is unchanged.
   */
  it('shows the Sync-Now-vs-Rebuild action-row explanation', () => {
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [mockConnector], loading: false, error: null, reload: mockReload,
    });
    renderPage();
    expect(screen.getByTestId('odoo-action-hint')).toHaveTextContent(/Sync Now fetches recent changes/i);
  });
});

// ── Empty-state CTA cleanup ───────────────────────────────────────────────────

describe('Empty-state CTA', () => {
  it('points an admin at the now-working Add Connector, with no stale coming-soon text', () => {
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [], loading: false, error: null, reload: mockReload,
    });
    renderPage();

    expect(screen.queryByText(/coming soon/i)).not.toBeInTheDocument();
    expect(screen.getByText(/Use Add Connector to connect a source system/i)).toBeInTheDocument();
    // The single Add Connector affordance is the toolbar entry point, and it is enabled (AF-1).
    expect(screen.getAllByRole('button', { name: /add connector/i })).toHaveLength(1);
    expect(screen.getByRole('button', { name: /add connector/i })).toBeEnabled();
  });
});

// ── adapter-component registry (D6) ──────────────────────────────────────────
//
// The page must not know which source systems exist. It asks the registry, and an adapter it has
// never heard of must still get the GENERIC connector experience - configuration included, because
// a connector nobody can configure is not supported at all.

describe('adapter registry composition', () => {
  function renderWithConnector(overrides: Record<string, unknown>) {
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [{ ...mockConnector, ...overrides }] as never,
      loading: false, error: null, reload: mockReload,
    });
    return renderPage();
  }

  it('renders the Odoo adapter row for an Odoo connector', async () => {
    renderWithConnector({});
    expect(await screen.findByTestId('odoo-actions')).toBeInTheDocument();
  });

  it('renders NO adapter row for an unregistered source system', async () => {
    renderWithConnector({ source_system: 'sap' });
    await screen.findByTestId('generic-connector-actions');
    expect(screen.queryByTestId('odoo-actions')).not.toBeInTheDocument();
  });

  it('still renders the generic configuration panel for an unregistered source system', async () => {
    // The generic panel used to live INSIDE the Odoo action row, so any other adapter rendered no
    // way to configure itself. That is the regression this pins.
    renderWithConnector({ source_system: 'sap' });
    expect(await screen.findByTestId('generic-connector-actions')).toBeInTheDocument();
  });

  it('renders the generic configuration panel for Odoo too, exactly once', async () => {
    renderWithConnector({});
    expect(await screen.findAllByTestId('generic-connector-actions')).toHaveLength(1);
  });

  it('leaks no Odoo markup into an unregistered adapter row', async () => {
    const { container } = renderWithConnector({ source_system: 'sap' });
    await screen.findByTestId('generic-connector-actions');
    expect(container.querySelectorAll('[data-testid^="odoo-"]')).toHaveLength(0);
  });
});

// ── C+1-D: connector-ID read cutover ────────────────────────────────────────

describe('C+1-D reads are addressed by connector instance', () => {
  const ODOO_A = 'aaaaaaaa-0000-4000-8000-00000000000a';
  const ODOO_B = 'bbbbbbbb-0000-4000-8000-00000000000b';

  const snapshotFor = (connectorId: string, modelName: string) => ({
    connector_id: connectorId,
    organization_id: TEST_ORG_ID,
    status: 'success',
    error: null,
    discovered_at: '2026-09-01T10:00:00Z',
    entities: [{
      name: modelName, group: 'sales', field_count: 2,
      available: true, accessible: true, recommended_for_sync: true,
      warnings: [] as string[], access_error: null,
    }],
  });

  function renderTwoOdooConnectors() {
    const a = { ...mockConnector, connector_id: ODOO_A };
    const b = { ...mockConnector, connector_id: ODOO_B };
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [a, b], loading: false, error: null, reload: mockReload,
    });
    return renderPage();
  }

  const idsPassedTo = (spy: { mock: { calls: unknown[][] } }) =>
    spy.mock.calls.map(c => c[0] as string);

  /**
   * THE REGRESSION THIS SUBPHASE EXISTS TO FIX.
   *
   * Before C+1-D both reads used source-wide routes and the effect was keyed on the organization,
   * so two Odoo connectors in one tenant issued the same tenant-wide request and rendered the same
   * data under two different connector names. Each row must now address its own instance.
   */
  it('two Odoo connectors each read their OWN history, discovery and Odoo detail', async () => {
    renderTwoOdooConnectors();

    for (const spy of [
      vi.mocked(readApi.getConnectorSyncHistory),
      vi.mocked(readApi.getConnectorDiscovery),
      vi.mocked(connectorsApi.getOdooDiscoveryDetail),
    ]) {
      await waitFor(() => {
        const ids = idsPassedTo(spy);
        expect(ids).toContain(ODOO_A);
        expect(ids).toContain(ODOO_B);
        // Nothing may be requested without an instance, and no id may be invented.
        expect(ids.every(id => id === ODOO_A || id === ODOO_B)).toBe(true);
      });
    }
  });

  it('renders each connector OWN discovery entities, never the other', async () => {
    vi.mocked(readApi.getConnectorDiscovery).mockImplementation(async (id: string) =>
      id === ODOO_A ? snapshotFor(ODOO_A, 'sale.order') : snapshotFor(ODOO_B, 'res.partner'));

    renderTwoOdooConnectors();

    const viewButtons = await screen.findAllByTestId('odoo-view-discovery-btn');
    expect(viewButtons).toHaveLength(2);

    await userEvent.click(viewButtons[0]);
    // 'sale.order' renders twice for a recommended entity (badge + model row), so count rather
    // than assume uniqueness. The property under test is that B's model is absent entirely.
    await waitFor(() => expect(screen.getAllByText('sale.order').length).toBeGreaterThan(0));
    expect(screen.queryAllByText('res.partner')).toHaveLength(0);
  });

  it('a refresh triggered on connector B stays B-only', async () => {
    vi.mocked(executionApi.runConnectorDiscovery).mockResolvedValue(
      execEnvelope('discovery') as never);
    renderTwoOdooConnectors();

    const discoverButtons = await screen.findAllByTestId('odoo-run-discovery-btn');

    // Wait for BOTH mount reads to land before clearing. findAllByTestId resolves once the buttons
    // render, which can precede React flushing the mount effects — clearing then would wipe nothing
    // and the mount's own A-and-B calls would be misread as refresh traffic.
    await waitFor(() => {
      expect(idsPassedTo(vi.mocked(readApi.getConnectorDiscovery))).toContain(ODOO_A);
      expect(idsPassedTo(vi.mocked(readApi.getConnectorDiscovery))).toContain(ODOO_B);
      expect(idsPassedTo(vi.mocked(connectorsApi.getOdooDiscoveryDetail))).toContain(ODOO_A);
      expect(idsPassedTo(vi.mocked(connectorsApi.getOdooDiscoveryDetail))).toContain(ODOO_B);
    });
    vi.mocked(readApi.getConnectorDiscovery).mockClear();
    vi.mocked(connectorsApi.getOdooDiscoveryDetail).mockClear();

    // Second row is connector B.
    await userEvent.click(discoverButtons[1]);

    await waitFor(() => {
      expect(vi.mocked(executionApi.runConnectorDiscovery)).toHaveBeenCalledWith(ODOO_B);
      // The property is B-ONLY, not a specific call count: React may re-run an effect without that
      // being a defect, whereas one request carrying A would be exactly the bug this guards.
      for (const spy of [
        vi.mocked(readApi.getConnectorDiscovery),
        vi.mocked(connectorsApi.getOdooDiscoveryDetail),
      ]) {
        const ids = idsPassedTo(spy);
        expect(ids.length).toBeGreaterThan(0);
        expect(ids).not.toContain(ODOO_A);
        expect(ids.every(id => id === ODOO_B)).toBe(true);
      }
    });
  });

  it('a sync on connector B refreshes only B history', async () => {
    vi.mocked(executionApi.syncConnectorNow).mockResolvedValue(syncResult());
    renderTwoOdooConnectors();

    const syncButtons = await screen.findAllByTestId('odoo-sync-btn');

    // Same reason as above: let the mount reads land before clearing.
    await waitFor(() => {
      expect(idsPassedTo(vi.mocked(readApi.getConnectorSyncHistory))).toContain(ODOO_A);
      expect(idsPassedTo(vi.mocked(readApi.getConnectorSyncHistory))).toContain(ODOO_B);
    });
    vi.mocked(readApi.getConnectorSyncHistory).mockClear();

    await userEvent.click(syncButtons[1]);

    await waitFor(() => {
      expect(vi.mocked(executionApi.syncConnectorNow)).toHaveBeenCalledWith(ODOO_B);
      const ids = idsPassedTo(vi.mocked(readApi.getConnectorSyncHistory));
      expect(ids.length).toBeGreaterThan(0);
      expect(ids).not.toContain(ODOO_A);
      expect(ids.every(id => id === ODOO_B)).toBe(true);
    });
  });
});

describe('C+1-D history truncation is honest', () => {
  function renderWithHistory(runs: ConnectorSyncRun[], hasMore: boolean) {
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [mockConnector], loading: false, error: null, reload: mockReload,
    });
    vi.mocked(readApi.getConnectorSyncHistory).mockResolvedValue(historyPage(runs, hasMore));
    return renderPage();
  }

  it('has_more=false keeps the existing exact-count wording', async () => {
    renderWithHistory([mockRun], false);
    expect(await screen.findByText('1 sync run')).toBeInTheDocument();
  });

  it('has_more=true says + instead of asserting a total it does not have', async () => {
    // pagination.total is null on this route, so the page size is NOT the run count.
    renderWithHistory([mockRun, { ...mockRun, sync_run_id: 'bbb-002' }], true);
    expect(await screen.findByText('2+ sync runs')).toBeInTheDocument();
    expect(screen.queryByText('2 sync runs')).not.toBeInTheDocument();
  });

  it('the drawer subtitle admits more runs exist when has_more=true', async () => {
    renderWithHistory([mockRun], true);
    await userEvent.click(await screen.findByTestId('history-cue'));
    expect(await screen.findByText(/more available/i)).toBeInTheDocument();
  });

  it('the drawer subtitle keeps Last N runs when has_more=false', async () => {
    renderWithHistory([mockRun], false);
    await userEvent.click(await screen.findByTestId('history-cue'));
    expect(await screen.findByText('Last 1 run')).toBeInTheDocument();
    expect(screen.queryByText(/more available/i)).not.toBeInTheDocument();
  });

  it('adds NO next-page control — C+1-D introduces no pagination interaction', async () => {
    renderWithHistory([mockRun], true);
    await userEvent.click(await screen.findByTestId('history-cue'));
    await screen.findByTestId('sync-history-panel');

    expect(screen.queryByText(/load more/i)).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /next|older|more runs/i })).not.toBeInTheDocument();
  });

  it('zero runs keeps the cue hidden', async () => {
    renderWithHistory([], false);
    await waitFor(() => expect(screen.getByTestId('odoo-actions')).toBeInTheDocument());
    expect(screen.queryByTestId('history-cue')).not.toBeInTheDocument();
  });

  it('a history failure does not break the connector card', async () => {
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [mockConnector], loading: false, error: null, reload: mockReload,
    });
    vi.mocked(readApi.getConnectorSyncHistory).mockRejectedValue(new Error('Request failed: 500'));

    renderPage();

    expect(await screen.findByTestId('odoo-actions')).toBeInTheDocument();
    expect(screen.queryByTestId('history-cue')).not.toBeInTheDocument();
  });

  it('a discovery-detail failure still renders the generic discovery result', async () => {
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [mockConnector], loading: false, error: null, reload: mockReload,
    });
    vi.mocked(readApi.getConnectorDiscovery).mockResolvedValue({
      connector_id: CONNECTOR_A, organization_id: TEST_ORG_ID,
      status: 'success', error: null, discovered_at: '2026-09-01T10:00:00Z',
      entities: [{
        name: 'sale.order', group: 'sales', field_count: 2,
        available: true, accessible: true, recommended_for_sync: true,
        warnings: [], access_error: null,
      }],
    });
    vi.mocked(connectorsApi.getOdooDiscoveryDetail)
      .mockRejectedValue(new Error('Request failed: 500'));

    renderPage();

    await userEvent.click(await screen.findByTestId('odoo-view-discovery-btn'));
    // The entity breakdown arrived; only the Odoo metadata is missing.
    await waitFor(() => expect(screen.getAllByText('sale.order').length).toBeGreaterThan(0));
    expect(screen.getByTestId('discovery-meta').textContent).toContain('—');
  });
});

// ── AF-1: Add Connector entry + type choice ──────────────────────────────────

describe('Add Connector entry (AF-1)', () => {
  it('opens the catalog-driven type choice from the page, and the connector table stays keyed by connector_id', async () => {
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [mockConnector], loading: false, error: null, reload: mockReload,
    });
    const user = userEvent.setup();
    renderPage();

    await user.click(screen.getByRole('button', { name: 'Add Connector' }));
    expect(await screen.findByRole('dialog')).toBeInTheDocument();
    expect(await screen.findByLabelText(/Catalog Type One/)).toBeInTheDocument();
    expect(screen.getByTestId(`connector-row-${mockConnector.connector_id}`)).toBeInTheDocument();
  });
});

describe('connector instance identity', () => {
  it('two connectors of the same source system render as two rows keyed by connector_id', () => {
    const second = { ...mockConnector, connector_id: '22222222-0000-0000-0000-000000000002' };
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [mockConnector, second], loading: false, error: null, reload: mockReload,
    });
    const errors = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    renderPage();

    expect(screen.getByTestId(`connector-row-${mockConnector.connector_id}`)).toBeInTheDocument();
    expect(screen.getByTestId(`connector-row-${second.connector_id}`)).toBeInTheDocument();
    expect(errors.mock.calls.some(c => String(c[0]).includes('same key'))).toBe(false);
    errors.mockRestore();
  });
});

// ── AF-4: generic capability-driven actions on the page ──────────────────────

describe('AF-4 generic connector actions on the page', () => {
  const BC_A = 'bcbcbcbc-0000-4000-8000-00000000000a';
  const BC_B = 'bcbcbcbc-0000-4000-8000-00000000000b';
  const bc = (id: string) => ({ ...mockConnector, connector_id: id, source_system: 'dynamics365_business_central' });

  beforeEach(() => {
    vi.mocked(readApi.getConnectorCapabilities).mockReset();
    vi.mocked(readApi.getConnectorCapabilities).mockImplementation(async (id: string) => ({
      connector_id: id, source_system: 'dynamics365_business_central', connector_type: 'erp',
      capabilities: ['discovery', 'incremental_sync', 'sync', 'test_connection'],
    }));
  });

  it('Odoo keeps its specialised row and never asks the generic capability route', async () => {
    vi.mocked(useConnectors).mockReturnValue({ connectors: [mockConnector], loading: false, error: null, reload: mockReload });
    renderPage();
    expect(await screen.findByTestId('odoo-actions')).toBeInTheDocument();
    expect(screen.getByTestId('odoo-backfill-btn')).toBeInTheDocument();
    expect(screen.queryByTestId(`generic-actions-${mockConnector.connector_id}`)).not.toBeInTheDocument();
    expect(readApi.getConnectorCapabilities).not.toHaveBeenCalled();
  });

  it('Business Central gets Test / Discovery / Sync from its capabilities, with no Backfill or Polling', async () => {
    vi.mocked(useConnectors).mockReturnValue({ connectors: [bc(BC_A)], loading: false, error: null, reload: mockReload });
    const { container } = renderPage();
    expect(await screen.findByTestId('generic-test-btn')).toBeInTheDocument();
    expect(screen.getByTestId('generic-discovery-btn')).toBeInTheDocument();
    expect(screen.getByTestId('generic-sync-btn')).toBeInTheDocument();
    expect(screen.getByTestId('configure-connector')).toBeInTheDocument();
    expect(container.querySelectorAll('[data-testid^="odoo-"]')).toHaveLength(0);
    expect(screen.queryByText(/rebuild events|backfill|polling/i)).not.toBeInTheDocument();
  });

  it('Odoo and Business Central side by side: each row gets its own kind of actions', async () => {
    vi.mocked(useConnectors).mockReturnValue({ connectors: [mockConnector, bc(BC_A)], loading: false, error: null, reload: mockReload });
    renderPage();
    expect(await screen.findByTestId(`generic-actions-${BC_A}`)).toBeInTheDocument();
    expect(screen.getByTestId('odoo-actions')).toBeInTheDocument();
    expect(vi.mocked(readApi.getConnectorCapabilities).mock.calls).toEqual([[BC_A]]);
  });

  it('two Business Central connectors render two independent rows, each targeting its own connector_id', async () => {
    vi.mocked(useConnectors).mockReturnValue({ connectors: [bc(BC_A), bc(BC_B)], loading: false, error: null, reload: mockReload });
    vi.mocked(executionApi.syncConnectorNow).mockImplementation(async (id: string) => ({
      connector_id: id, source_system: 'dynamics365_business_central', operation: 'sync', status: 'succeeded',
      started_at: '2026-10-05T10:00:00Z', completed_at: '2026-10-05T10:00:05Z', message: null, warnings: [],
      run_id: 'r', records_fetched: 1, events_published: 1, duplicates_skipped: 0, failed_records: 0,
    }));
    renderPage();
    await waitFor(() => expect(screen.getAllByTestId('generic-sync-btn')).toHaveLength(2));
    expect(screen.getByTestId(`connector-row-${BC_A}`)).toBeInTheDocument();
    expect(screen.getByTestId(`connector-row-${BC_B}`)).toBeInTheDocument();

    const rowB = screen.getByTestId(`generic-actions-${BC_B}`);
    await userEvent.click(rowB.querySelector('[data-testid="generic-sync-btn"]') as HTMLElement);
    await waitFor(() => expect(rowB.querySelector('[data-testid="generic-feedback"]')).not.toBeNull());
    expect(vi.mocked(executionApi.syncConnectorNow).mock.calls).toEqual([[BC_B]]);
    expect(screen.getByTestId(`generic-actions-${BC_A}`).querySelector('[data-testid="generic-feedback"]')).toBeNull();
    expect(vi.mocked(readApi.getConnectorCapabilities).mock.calls.map(c => c[0]).sort()).toEqual([BC_A, BC_B]);
  });
});

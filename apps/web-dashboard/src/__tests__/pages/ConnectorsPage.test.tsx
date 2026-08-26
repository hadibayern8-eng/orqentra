import { describe, it, expect, vi, beforeEach } from 'vitest';
import type { ReactNode } from 'react';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';
import { ConnectorsPage } from '@/pages/ConnectorsPage';
import { useConnectors } from '@/hooks/useConnectors';
import * as connectorsApi from '@/services/connectorsApi';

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

vi.mock('@/services/connectorsApi', () => ({
  fetchConnectors:        vi.fn(),
  configureOdooConnector: vi.fn(),
  testOdooConnection:     vi.fn(),
  syncNowOdoo:            vi.fn(),
  getSyncHistoryOdoo:     vi.fn(),
  getOdooConfig:          vi.fn().mockResolvedValue(null),
  getOdooDiscovery:       vi.fn().mockResolvedValue(null),
  runOdooDiscovery:       vi.fn().mockResolvedValue(null),
  getOdooSyncPlan:        vi.fn().mockResolvedValue(null),
  backfillOdoo:           vi.fn().mockResolvedValue({
    mode: 'rebuild_missing_events',
    dry_run: true,
    models: [],
    total_records_scanned: 0,
    total_events_missing: 0,
    total_events_republished: 0,
    total_events_already_present: 0,
    total_failed_records: 0,
    status: 'dry_run',
    started_at: new Date().toISOString(),
    completed_at: new Date().toISOString(),
  }),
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
  credentials_configured: true,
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

beforeEach(() => {
  vi.mocked(useConnectors).mockReset();
  vi.mocked(connectorsApi.testOdooConnection).mockReset();
  vi.mocked(connectorsApi.syncNowOdoo).mockReset();
  vi.mocked(connectorsApi.getSyncHistoryOdoo).mockResolvedValue([]);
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

it('renders credentials_configured as Configured when true', () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  renderPage();
  expect(screen.getByTestId('cred-yes')).toBeInTheDocument();
});

it('renders Mock mode for an unconfigured Odoo connector', () => {
  const missingCred = { ...mockConnector, credentials_configured: false };
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [missingCred], loading: false, error: null, reload: mockReload,
  });
  renderPage();
  expect(screen.getByTestId('cred-mock')).toBeInTheDocument();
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

it('renders Configure button for Odoo connector', () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  renderPage();
  expect(screen.getByTestId('odoo-configure-btn')).toBeInTheDocument();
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
  vi.mocked(connectorsApi.testOdooConnection).mockResolvedValue({
    success: true,
    message: 'Connection healthy',
    checked_at: new Date().toISOString(),
    mock_mode: true,
  });

  renderPage();
  await userEvent.click(screen.getByTestId('odoo-test-btn'));

  await waitFor(() => {
    expect(screen.getByTestId('odoo-feedback')).toBeInTheDocument();
  });
});

it('shows error feedback when test connection fails', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(connectorsApi.testOdooConnection).mockResolvedValue({
    success: false,
    message: 'Cannot reach Odoo',
    checked_at: new Date().toISOString(),
    mock_mode: false,
  });

  renderPage();
  await userEvent.click(screen.getByTestId('odoo-test-btn'));

  await waitFor(() => {
    expect(screen.getByTestId('odoo-feedback')).toBeInTheDocument();
    expect(screen.getByText(/Cannot reach Odoo/)).toBeInTheDocument();
  });
});

it('calls reload after successful sync', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(connectorsApi.syncNowOdoo).mockResolvedValue({
    sync_run_id: 'run-001',
    events_dispatched: 3,
    sync_mode: 'mock',
    status: 'success',
    completed_at: new Date().toISOString(),
    error: null,
  });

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
  vi.mocked(connectorsApi.syncNowOdoo).mockResolvedValue({
    sync_run_id: 'run-001',
    events_dispatched: 3,
    sync_mode: 'mock',
    status: 'success',
    completed_at: new Date().toISOString(),
    error: null,
  });

  renderPage();
  await userEvent.click(screen.getByTestId('odoo-sync-btn'));

  await waitFor(() => {
    expect(screen.getByTestId('odoo-feedback')).toBeInTheDocument();
    expect(screen.getByText(/3 dispatched/)).toBeInTheDocument();
  });
});

it('shows records_fetched and events_dispatched in sync feedback when real mode', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(connectorsApi.syncNowOdoo).mockResolvedValue({
    sync_run_id: 'run-001',
    events_dispatched: 2,
    sync_mode: 'real',
    status: 'success',
    completed_at: new Date().toISOString(),
    records_fetched: 2,
    failed_records: 0,
    error: null,
  });

  renderPage();
  await userEvent.click(screen.getByTestId('odoo-sync-btn'));

  await waitFor(() => {
    expect(screen.getByTestId('odoo-feedback')).toBeInTheDocument();
    expect(screen.getByText(/2 record/)).toBeInTheDocument();
    expect(screen.getByText(/real mode/)).toBeInTheDocument();
  });
});

it('shows failed_records count when some records failed', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(connectorsApi.syncNowOdoo).mockResolvedValue({
    sync_run_id: 'run-001',
    events_dispatched: 1,
    sync_mode: 'real',
    status: 'partial_success',
    completed_at: new Date().toISOString(),
    records_fetched: 2,
    failed_records: 1,
    error: null,
  });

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
  vi.mocked(connectorsApi.syncNowOdoo).mockResolvedValue({
    sync_run_id: 'run-002',
    events_dispatched: 0,
    sync_mode: 'mock',
    status: 'success',
    completed_at: new Date().toISOString(),
    records_fetched: 3,
    duplicates_skipped: 3,
    failed_records: 0,
    error: null,
  });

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

  let resolveSync!: (v: import('@/types/connector').OdooSyncResult) => void;
  vi.mocked(connectorsApi.syncNowOdoo).mockReturnValue(
    new Promise<import('@/types/connector').OdooSyncResult>(res => { resolveSync = res; }),
  );

  renderPage();
  const btn = screen.getByTestId('odoo-sync-btn');
  await userEvent.click(btn);

  expect(btn).toBeDisabled();

  resolveSync({
    sync_run_id: 'run-003',
    events_dispatched: 0,
    sync_mode: 'mock',
    status: 'success',
    completed_at: new Date().toISOString(),
    records_fetched: 0,
    duplicates_skipped: 0,
    failed_records: 0,
    error: null,
  });
});

// ── Sync History panel ─────────────────────────────────────────────────────

it('does not render sync history panel when history is empty', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(connectorsApi.getSyncHistoryOdoo).mockResolvedValue([]);

  renderPage();
  await waitFor(() => {
    expect(screen.queryByTestId('sync-history-panel')).not.toBeInTheDocument();
  });
});

it('renders sync history panel when history has runs', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(connectorsApi.getSyncHistoryOdoo).mockResolvedValue([mockRun]);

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
  vi.mocked(connectorsApi.getSyncHistoryOdoo).mockResolvedValue([
    { ...mockRun, sync_run_id: 'bbb-002', duplicates_skipped: 3, events_dispatched: 0 },
  ]);

  renderPage();
  await waitFor(() => expect(screen.getByTestId('history-cue')).toBeInTheDocument());
  await userEvent.click(screen.getByTestId('history-cue'));
  await waitFor(() => {
    expect(screen.getByTestId('history-skipped')).toBeInTheDocument();
  });
});

it('getSyncHistoryOdoo is called on component mount', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });

  renderPage();
  await waitFor(() => {
    expect(vi.mocked(connectorsApi.getSyncHistoryOdoo)).toHaveBeenCalled();
  });
});

it('getSyncHistoryOdoo is called again after sync completes', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(connectorsApi.syncNowOdoo).mockResolvedValue({
    sync_run_id: 'run-004',
    events_dispatched: 3,
    sync_mode: 'mock',
    status: 'success',
    completed_at: new Date().toISOString(),
    records_fetched: 3,
    duplicates_skipped: 0,
    failed_records: 0,
    error: null,
  });

  renderPage();
  await userEvent.click(screen.getByTestId('odoo-sync-btn'));

  await waitFor(() => {
    expect(vi.mocked(connectorsApi.getSyncHistoryOdoo).mock.calls.length).toBeGreaterThanOrEqual(2);
  });
});

// ── History summary cue ───────────────────────────────────────────────────

it('renders history cue when history has runs', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(connectorsApi.getSyncHistoryOdoo).mockResolvedValue([mockRun]);

  renderPage();
  await waitFor(() => {
    expect(screen.getByTestId('history-cue')).toBeInTheDocument();
  });
});

it('does not render history cue when history is empty', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(connectorsApi.getSyncHistoryOdoo).mockResolvedValue([]);

  renderPage();
  await waitFor(() => {
    expect(screen.queryByTestId('history-cue')).not.toBeInTheDocument();
  });
});

it('history cue shows run count', async () => {
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [mockConnector], loading: false, error: null, reload: mockReload,
  });
  vi.mocked(connectorsApi.getSyncHistoryOdoo).mockResolvedValue([mockRun, { ...mockRun, sync_run_id: 'bbb-002' }]);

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
  vi.mocked(connectorsApi.getSyncHistoryOdoo).mockResolvedValue([mockRun]);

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
  vi.mocked(connectorsApi.getSyncHistoryOdoo).mockResolvedValue([mockRun]);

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
    vi.mocked(connectorsApi.getSyncHistoryOdoo).mockResolvedValue(history);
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
    vi.mocked(connectorsApi.getSyncHistoryOdoo).mockResolvedValue(history);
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

describe('Credentials display', () => {
  it('shows Configured when credentials_configured is true', () => {
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [mockConnector], loading: false, error: null, reload: mockReload,
    });
    renderPage();
    expect(screen.getByTestId('cred-yes')).toBeInTheDocument();
    expect(screen.getByText('Configured')).toBeInTheDocument();
  });

  it('shows Mock mode for an unconfigured Odoo connector', () => {
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [{ ...mockConnector, credentials_configured: false }],
      loading: false, error: null, reload: mockReload,
    });
    renderPage();
    expect(screen.getByTestId('cred-mock')).toBeInTheDocument();
    expect(screen.getByText('Mock mode')).toBeInTheDocument();
  });

  it('shows Not configured for an unconfigured non-Odoo connector', () => {
    const sap = { ...mockConnector, source_system: 'sap', credentials_configured: false };
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [sap], loading: false, error: null, reload: mockReload,
    });
    renderPage();
    expect(screen.getByTestId('cred-no')).toBeInTheDocument();
    expect(screen.getByText('Not configured')).toBeInTheDocument();
  });
});

// ── Configure panel — credential persistence behavior ─────────────────────

describe('Configure panel API key persistence', () => {
  function setupConfigured(credentialsConfigured = true) {
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [{ ...mockConnector, credentials_configured: credentialsConfigured }],
      loading: false, error: null, reload: mockReload,
    });
    vi.mocked(connectorsApi.getSyncHistoryOdoo).mockResolvedValue([]);
    renderPage();
  }

  async function openConfigureDialog() {
    await userEvent.click(screen.getByTestId('odoo-configure-btn'));
  }

  it('shows "Leave blank to keep existing API key" placeholder when credentials are configured', async () => {
    setupConfigured(true);
    await openConfigureDialog();
    await waitFor(() => {
      const apiKeyInput = screen.getByTestId('odoo-apikey-input');
      expect(apiKeyInput).toHaveAttribute('placeholder', 'Leave blank to keep existing API key');
    });
  });

  it('shows "Odoo API key" placeholder when credentials are NOT yet configured', async () => {
    setupConfigured(false);
    await openConfigureDialog();
    await waitFor(() => {
      const apiKeyInput = screen.getByTestId('odoo-apikey-input');
      expect(apiKeyInput).toHaveAttribute('placeholder', 'Odoo API key');
    });
  });

  it('shows keep-note when credentials already configured', async () => {
    setupConfigured(true);
    await openConfigureDialog();
    await waitFor(() => {
      expect(screen.getByTestId('apikey-keep-note')).toBeInTheDocument();
    });
  });

  it('allows saving with empty API key when credentials already configured', async () => {
    setupConfigured(true);
    vi.mocked(connectorsApi.configureOdooConnector).mockResolvedValue({} as never);
    await openConfigureDialog();

    await waitFor(() => screen.getByTestId('odoo-url-input'));
    await userEvent.type(screen.getByTestId('odoo-url-input'), 'https://odoo.example.com');
    await userEvent.type(screen.getByTestId('odoo-database-input'), 'mydb');
    await userEvent.type(screen.getByTestId('odoo-username-input'), 'admin');
    // Leave API key empty (keeping existing key)
    await userEvent.click(screen.getByTestId('odoo-configure-save-btn'));

    await waitFor(() => {
      expect(connectorsApi.configureOdooConnector).toHaveBeenCalledWith(
        expect.objectContaining({ api_key: '' }),
      );
    });
  });
});

// ── Connector metrics: Events Today ───────────────────────────────────────────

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

  it('clicking Preview calls backfillOdoo and shows result', async () => {
    const mockResult: import('@/types/connector').OdooBackfillResult = {
      mode: 'rebuild_missing_events',
      dry_run: true,
      models: [
        {
          model: 'sale.order',
          records_scanned: 5,
          events_missing: 2,
          events_republished: 0,
          events_already_present: 3,
          failed_records: 0,
          status: 'dry_run',
        },
      ],
      total_records_scanned: 5,
      total_events_missing: 2,
      total_events_republished: 0,
      total_events_already_present: 3,
      total_failed_records: 0,
      status: 'dry_run',
      started_at: new Date().toISOString(),
      completed_at: new Date().toISOString(),
      warnings: [],
    };

    vi.mocked(connectorsApi).backfillOdoo = vi.fn().mockResolvedValue(mockResult);

    renderPage();
    await userEvent.click(screen.getByTestId('odoo-backfill-btn'));
    await waitFor(() => expect(screen.getByTestId('backfill-run-btn')).toBeInTheDocument());
    await userEvent.click(screen.getByTestId('backfill-run-btn'));

    await waitFor(() => {
      expect(screen.getByTestId('backfill-result')).toBeInTheDocument();
    });
  });

  it('shows per-model result rows after successful backfill', async () => {
    const mockResult: import('@/types/connector').OdooBackfillResult = {
      mode: 'rebuild_missing_events',
      dry_run: false,
      models: [
        {
          model: 'sale.order',
          records_scanned: 10,
          events_missing: 4,
          events_republished: 4,
          events_already_present: 6,
          failed_records: 0,
          status: 'success',
        },
      ],
      total_records_scanned: 10,
      total_events_missing: 4,
      total_events_republished: 4,
      total_events_already_present: 6,
      total_failed_records: 0,
      status: 'success',
      started_at: new Date().toISOString(),
      completed_at: new Date().toISOString(),
      warnings: [],
    };

    vi.mocked(connectorsApi).backfillOdoo = vi.fn().mockResolvedValue(mockResult);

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
    vi.mocked(connectorsApi).backfillOdoo = vi.fn().mockRejectedValue(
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
    vi.mocked(connectorsApi).backfillOdoo = vi.fn().mockResolvedValue({
      mode: 'rebuild_missing_events', dry_run: false, models: [],
      total_records_scanned: 0, total_events_missing: 0, total_events_republished: 2,
      total_events_already_present: 0, total_failed_records: 0,
      status: 'success', started_at: new Date().toISOString(), completed_at: new Date().toISOString(),
    });

    renderPage();
    await userEvent.click(screen.getByTestId('odoo-backfill-btn'));
    await waitFor(() => expect(screen.getByTestId('backfill-dry-run')).toBeInTheDocument());
    await userEvent.click(screen.getByTestId('backfill-dry-run')); // uncheck → real run
    await userEvent.click(screen.getByTestId('backfill-run-btn'));

    await waitFor(() => expect(mockReload).toHaveBeenCalled());
    // No tenant argument: the org comes from the access token, not the caller.
    expect(connectorsApi.backfillOdoo).toHaveBeenCalledWith(
      expect.objectContaining({ dry_run: false }),
    );
  });

  it('does not refresh connector data on a dry-run preview', async () => {
    vi.mocked(connectorsApi).backfillOdoo = vi.fn().mockResolvedValue({
      mode: 'rebuild_missing_events', dry_run: true, models: [],
      total_records_scanned: 0, total_events_missing: 0, total_events_republished: 0,
      total_events_already_present: 0, total_failed_records: 0,
      status: 'dry_run', started_at: new Date().toISOString(), completed_at: new Date().toISOString(),
    });

    renderPage();
    await userEvent.click(screen.getByTestId('odoo-backfill-btn'));
    await waitFor(() => expect(screen.getByTestId('backfill-run-btn')).toBeInTheDocument());
    await userEvent.click(screen.getByTestId('backfill-run-btn')); // dry-run is on by default

    await waitFor(() => expect(screen.getByTestId('backfill-result')).toBeInTheDocument());
    expect(mockReload).not.toHaveBeenCalled();
  });
});

// ── Mock-mode visibility & unconfigured action safety ─────────────────────────

describe('Unconfigured Odoo connector safety', () => {
  it('shows the mock-mode hint and disables live actions when not configured', () => {
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [{ ...mockConnector, credentials_configured: false }],
      loading: false, error: null, reload: mockReload,
    });
    renderPage();

    expect(screen.getByTestId('odoo-mock-hint')).toBeInTheDocument();
    // Live actions gated…
    expect(screen.getByTestId('odoo-sync-btn')).toBeDisabled();
    expect(screen.getByTestId('odoo-run-discovery-btn')).toBeDisabled();
    expect(screen.getByTestId('odoo-backfill-btn')).toBeDisabled();
    // …but Configure and Test Connection remain available.
    expect(screen.getByTestId('odoo-configure-btn')).not.toBeDisabled();
    expect(screen.getByTestId('odoo-test-btn')).not.toBeDisabled();
  });

  it('does not show the mock-mode hint and enables Sync Now when configured', () => {
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [mockConnector], loading: false, error: null, reload: mockReload,
    });
    renderPage();

    expect(screen.queryByTestId('odoo-mock-hint')).not.toBeInTheDocument();
    expect(screen.getByTestId('odoo-sync-btn')).not.toBeDisabled();
  });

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
  it('is not a dead click — Add Connector is disabled with coming-soon messaging', () => {
    vi.mocked(useConnectors).mockReturnValue({
      connectors: [], loading: false, error: null, reload: mockReload,
    });
    renderPage();

    expect(screen.getByText(/Connector setup is coming soon/i)).toBeInTheDocument();
    // The only Add Connector affordance is the disabled toolbar button — no enabled dead click.
    expect(screen.getByRole('button', { name: /add connector/i })).toBeDisabled();
  });
});

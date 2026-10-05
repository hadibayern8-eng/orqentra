import { describe, it, expect, vi, beforeEach } from 'vitest';
import type { ReactNode } from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';
import { ConnectorsPage } from '@/pages/ConnectorsPage';
import { useConnectors } from '@/hooks/useConnectors';
import * as executionApi from '@/services/connectorExecutionApi';
import * as readApi from '@/services/connectorReadApi';
import * as AuthModule from '@/context/AuthContext';

/**
 * Phase D3D-C — role-aware rendering of the connector surface.
 *
 * THESE ARE UX TESTS, NOT SECURITY TESTS.
 *
 * A hidden button is not a control. `orqentra-api` denies ConnectorOperate and ConnectorManage
 * routes to unauthorized roles regardless of what this page renders, and that is what the D3D-B
 * backend suites prove. What these tests establish is narrower and worth having on its own terms:
 * **the dashboard does not offer an action the server will refuse**, so a user is never invited to
 * fail.
 *
 * Read every assertion below as "the backend denies this role, therefore the frontend does not offer
 * the control" — never as "this role cannot do it because the button is absent".
 *
 * HIDDEN, NOT DISABLED. A role-forbidden action is not rendered at all: no placeholder, no greyed
 * lock, no "admins only" tooltip. Advertising a capability to someone who cannot use it is noise,
 * and a disabled control is reserved for the case where the role IS authorized but connector state
 * temporarily prevents the action — proven separately below.
 */

vi.mock('@/hooks/useConnectors', () => ({ useConnectors: vi.fn() }));

const TEST_ORG_ID = '00000000-0000-0000-0000-000000000001';
vi.mock('@/context/OrganizationContext', () => ({
  useOrganization: () => ({
    organization: { id: TEST_ORG_ID, name: 'Role Test Org', slug: 'role-test', timezone: 'UTC', region: 'eu-west' },
    loading: false,
    error: null,
  }),
  OrganizationProvider: ({ children }: { children: ReactNode }) => children,
}));

vi.mock('@/services/connectorExecutionApi', () => ({
  testConnectorConnection: vi.fn(),
  runConnectorDiscovery:   vi.fn(),
  syncConnectorNow:        vi.fn(),
}));

vi.mock('@/services/connectorsApi', () => ({
  fetchConnectors:        vi.fn(),
  getOdooDiscoveryDetail: vi.fn().mockResolvedValue(null),
}));

// C+1-D: the two source-wide reads moved to the connector-id-addressed generic read client.
vi.mock('@/services/connectorReadApi', () => ({
  getConnectorSyncHistory: vi.fn().mockResolvedValue({ runs: [], hasMore: false, cursor: null }),
  getConnectorDiscovery:   vi.fn().mockResolvedValue(null),
  // AF-4: the generic row's per-connector capability read.
  getConnectorCapabilities: vi.fn(),
}));

vi.mock('@/context/AuthContext', async (importOriginal) => ({
  ...(await importOriginal<typeof AuthModule>()),
  useAuth: vi.fn(),
}));

const minimalTheme = createLightTheme({
  10: '#fff', 20: '#fff', 30: '#fff', 40: '#fff', 50: '#fff',
  60: '#fff', 70: '#fff', 80: '#3478F6', 90: '#fff', 100: '#fff',
  110: '#fff', 120: '#fff', 130: '#fff', 140: '#fff', 150: '#fff', 160: '#fff',
});

const mockReload = vi.fn();

function connector(overrides: Record<string, unknown> = {}) {
  return {
    connector_id: '11111111-0000-0000-0000-000000000001',
    organization_id: TEST_ORG_ID,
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
    ...overrides,
  };
}

/** Signs the page in as an organization role, optionally alongside a platform role. */
function signedInAs(role: string | null, platformRole: string | null = null) {
  vi.mocked(AuthModule.useAuth).mockReturnValue({
    status: 'authenticated',
    user: role === null ? null : {
      userId: '10000000-0000-0000-0000-000000000001',
      organizationId: TEST_ORG_ID,
      role,
      platformRole,
    },
    signIn: vi.fn(),
    completeMfaChallenge: vi.fn(),
    signOut: vi.fn(),
    endSessionAfterSecurityChange: vi.fn(),
    signOutWarning: null,
    sessionNotice: null,
  } as unknown as ReturnType<typeof AuthModule.useAuth>);
}

function renderAs(role: string | null, opts: { platformRole?: string | null; connectorOverrides?: Record<string, unknown> } = {}) {
  signedInAs(role, opts.platformRole ?? null);
  vi.mocked(useConnectors).mockReturnValue({
    connectors: [connector(opts.connectorOverrides)] as never,
    loading: false,
    error: null,
    reload: mockReload,
  });

  return render(
    <FluentProvider theme={minimalTheme}>
      <MemoryRouter>
        <ConnectorsPage />
      </MemoryRouter>
    </FluentProvider>,
  );
}

/** Every control the API gates behind ConnectorOperate. */
const OPERATE_CONTROLS = ['odoo-test-btn', 'odoo-sync-btn', 'odoo-run-discovery-btn'];

/** Every control the API gates behind ConnectorManage. */
const MANAGE_CONTROLS = ['configure-connector', 'odoo-backfill-btn'];

function expectAbsent(testIds: string[]) {
  for (const id of testIds) {
    expect(screen.queryByTestId(id), `${id} must not be rendered`).not.toBeInTheDocument();
  }
}

function expectPresent(testIds: string[]) {
  for (const id of testIds) {
    expect(screen.getByTestId(id)).toBeInTheDocument();
  }
}

/** The read surface every valid role keeps. D3D-C must not narrow it. */
function expectReadSurfaceIntact() {
  expect(screen.getByTestId('connectors-table')).toBeInTheDocument();
  expect(screen.getByTestId('cred-unknown')).toBeInTheDocument();
  expect(screen.getByTestId('events-today-count')).toBeInTheDocument();
  expect(screen.getByTestId('connectors-reload')).toBeInTheDocument();
}

beforeEach(() => {
  vi.mocked(useConnectors).mockReset();
  vi.mocked(AuthModule.useAuth).mockReset();
  mockReload.mockReset();
});

// ── Read-only roles ─────────────────────────────────────────────────────────

describe.each(['analyst', 'employee'])('%s (read only)', role => {
  it('keeps the whole read surface', () => {
    renderAs(role);
    expectReadSurfaceIntact();
  });

  it('is offered no Operate control', () => {
    renderAs(role);
    expectAbsent(OPERATE_CONTROLS);
  });

  it('is offered no Manage control', () => {
    renderAs(role);
    expectAbsent(MANAGE_CONTROLS);
  });

  it('is not offered Add Connector', () => {
    renderAs(role);
    expect(screen.queryByText('Add Connector')).not.toBeInTheDocument();
  });

  /**
   * The point of hiding rather than disabling: there is nothing to click, so this role cannot
   * produce a 403 from the connector surface by using the UI as designed.
   */
  it('has no forbidden control left focusable or clickable', () => {
    renderAs(role);
    for (const id of [...OPERATE_CONTROLS, ...MANAGE_CONTROLS]) {
      expect(screen.queryByTestId(id)).toBeNull();
    }
  });

  it('is not told about actions it does not have', () => {
    renderAs(role);
    expect(screen.queryByTestId('odoo-action-hint')).not.toBeInTheDocument();
  });
});

// ── Operate roles ───────────────────────────────────────────────────────────

describe.each(['manager', 'executive'])('%s (read + operate)', role => {
  it('keeps the whole read surface', () => {
    renderAs(role);
    expectReadSurfaceIntact();
  });

  it('is offered every Operate control', () => {
    renderAs(role);
    expectPresent(OPERATE_CONTROLS);
  });

  it('is offered no Manage control', () => {
    renderAs(role);
    expectAbsent(MANAGE_CONTROLS);
  });

  it('is not offered Add Connector', () => {
    renderAs(role);
    expect(screen.queryByText('Add Connector')).not.toBeInTheDocument();
  });
});

/**
 * Executive sits above manager in the documented ordering and gets exactly the same connector
 * controls. The frontend mirrors the backend's explicit sets, not a hierarchy — if a rank
 * comparison ever crept in, executive would silently gain Manage.
 */
it('gives executive the same connector controls as manager, not more', () => {
  const asManager = renderAs('manager');
  const managerHasOperate = OPERATE_CONTROLS.every(id => screen.queryByTestId(id) !== null);
  const managerHasManage = MANAGE_CONTROLS.some(id => screen.queryByTestId(id) !== null);
  asManager.unmount();

  renderAs('executive');
  const executiveHasOperate = OPERATE_CONTROLS.every(id => screen.queryByTestId(id) !== null);
  const executiveHasManage = MANAGE_CONTROLS.some(id => screen.queryByTestId(id) !== null);

  expect(executiveHasOperate).toBe(managerHasOperate);
  expect(executiveHasManage).toBe(managerHasManage);
  expect(executiveHasManage).toBe(false);
});

// ── Admin ───────────────────────────────────────────────────────────────────

describe('admin (read + operate + manage)', () => {
  it('keeps the whole read surface', () => {
    renderAs('admin');
    expectReadSurfaceIntact();
  });

  it('is offered every Operate control', () => {
    renderAs('admin');
    expectPresent(OPERATE_CONTROLS);
  });

  it('is offered every Manage control', () => {
    renderAs('admin');
    expectPresent(MANAGE_CONTROLS);
  });

  it('is offered Add Connector', () => {
    renderAs('admin');
    expect(screen.getAllByText('Add Connector').length).toBeGreaterThanOrEqual(1);
  });

  /**
   * AF-1: Add Connector is built far enough to be honest — it opens the server-catalog type choice — so for the one
   * role the backend authorizes (ConnectorManage) it is enabled. Every other role still gets NO control at all.
   */
  it('sees Add Connector enabled, with no coming-soon placeholder', () => {
    renderAs('admin');
    const button = screen.getByRole('button', { name: 'Add Connector' });
    expect(button).toBeEnabled();
    expect(screen.queryByText(/coming soon/i)).not.toBeInTheDocument();
  });
});

// ── Role-hidden vs state-disabled ───────────────────────────

describe('role-forbidden is hidden; state-prevented is disabled', () => {
  /**
   * THE DISTINCTION THIS PHASE TURNS ON, RE-BASED IN D5-B2.
   *
   * It used to be demonstrated with a connector whose credentials were not configured — one
   * "running in mock mode" until they were. D5 removed the field that claimed to know (a derived
   * reference is true from birth and proves nothing about a stored secret) and retired mock mode
   * with it, so the page no longer pre-disables anything on a guess. An operation that cannot run
   * is refused by the API and reported with its blocked reason.
   *
   * THE PROPERTY IS UNCHANGED and still has a real state to demonstrate it: an operation already
   * in flight. An authorized admin SEES the other controls, disabled, because the action becomes
   * available again once the state clears. An analyst does not see them at all, because no change
   * of connector state would ever make the action available to that role.
   */
  it('shows an authorized admin the control disabled when connector state prevents it', async () => {
    // A call that never settles holds the page in its in-flight state for the assertion.
    vi.mocked(executionApi.testConnectorConnection).mockReturnValue(new Promise(() => {}) as never);
    renderAs('admin');

    fireEvent.click(screen.getByTestId('odoo-test-btn'));

    await waitFor(() => expect(screen.getByTestId('odoo-sync-btn')).toBeDisabled());
    // Rendered and disabled — not hidden. That is the whole distinction.
    expect(screen.getByTestId('odoo-sync-btn')).toBeInTheDocument();
    expect(screen.getByTestId('odoo-backfill-btn')).toBeDisabled();
  });

  it('shows an unauthorized analyst nothing at all in the same state', () => {
    vi.mocked(executionApi.testConnectorConnection).mockReturnValue(new Promise(() => {}) as never);
    renderAs('analyst');

    // There is no control to click, so the in-flight state is unreachable — and the controls are
    // absent, not merely disabled.
    expect(screen.queryByTestId('odoo-test-btn')).not.toBeInTheDocument();
    expect(screen.queryByTestId('odoo-sync-btn')).not.toBeInTheDocument();
    expect(screen.queryByTestId('odoo-backfill-btn')).not.toBeInTheDocument();
  });
});

// ── platform_role must not escalate ─────────────────────────────────────────

describe('platform_role never grants connector capability', () => {
  it('leaves a platform super_admin who is an employee with read only', () => {
    renderAs('employee', { platformRole: 'super_admin' });
    expectReadSurfaceIntact();
    expectAbsent([...OPERATE_CONTROLS, ...MANAGE_CONTROLS]);
  });

  it('leaves a platform super_admin who is a manager with read and operate only', () => {
    renderAs('manager', { platformRole: 'super_admin' });
    expectPresent(OPERATE_CONTROLS);
    expectAbsent(MANAGE_CONTROLS);
  });

  it('gives a platform super_admin who is an admin the full set, through the tenant role', () => {
    renderAs('admin', { platformRole: 'super_admin' });
    expectPresent([...OPERATE_CONTROLS, ...MANAGE_CONTROLS]);
  });
});

// ── Fail closed ─────────────────────────────────────────────────────────────

describe('unusable identity', () => {
  it('offers no action when there is no authenticated user', () => {
    renderAs(null);
    expectAbsent([...OPERATE_CONTROLS, ...MANAGE_CONTROLS]);
  });

  it.each(['ADMIN', 'Admin', 'admin ', ' admin', 'super_admin', ''])(
    'offers no action for the invalid role %j',
    role => {
      renderAs(role);
      expectAbsent([...OPERATE_CONTROLS, ...MANAGE_CONTROLS]);
    },
  );
});

// ── AF-4: generic capability-driven row, per role ─────────────────────────────
//
// A Business Central connector has no adapter-specific row, so it gets the generic one. What each role sees is the
// existing permission model (Operate = admin/executive/manager, Manage = admin) INTERSECTED with the connector's own
// capability response. Capability alone grants nothing.

describe('AF-4 generic row role matrix (Business Central, capabilities test_connection/discovery/sync/incremental_sync)', () => {
  const BC = { connector_id: 'bcbcbcbc-0000-4000-8000-00000000000a', source_system: 'dynamics365_business_central' };
  const GENERIC_OPERATE = ['generic-test-btn', 'generic-discovery-btn', 'generic-sync-btn'];

  beforeEach(() => {
    vi.mocked(readApi.getConnectorCapabilities).mockReset();
    vi.mocked(readApi.getConnectorCapabilities).mockResolvedValue({
      connector_id: BC.connector_id, source_system: BC.source_system, connector_type: 'erp',
      capabilities: ['discovery', 'incremental_sync', 'sync', 'test_connection'],
    });
  });

  it('admin: Configure + Test + Discovery + Sync; no Backfill', async () => {
    renderAs('admin', { connectorOverrides: BC });
    await waitFor(() => expectPresent(GENERIC_OPERATE));
    expectPresent(['configure-connector']);
    expectAbsent(['odoo-backfill-btn', ...OPERATE_CONTROLS]);
    expect(screen.queryByText(/rebuild events|backfill/i)).not.toBeInTheDocument();
  });

  it.each(['manager', 'executive'])('%s: Test + Discovery + Sync; no Configure, no Backfill', async role => {
    renderAs(role, { connectorOverrides: BC });
    await waitFor(() => expectPresent(GENERIC_OPERATE));
    expectAbsent(['configure-connector', 'odoo-backfill-btn']);
  });

  it.each(['analyst', 'employee'])('%s: capability present but no operation and no capability request', async role => {
    renderAs(role, { connectorOverrides: BC });
    expectReadSurfaceIntact();
    await new Promise(r => setTimeout(r, 20));
    expectAbsent([...GENERIC_OPERATE, 'configure-connector']);
    expect(readApi.getConnectorCapabilities).not.toHaveBeenCalled();
  });

  it('capability failure leaves Configure available to admin', async () => {
    vi.mocked(readApi.getConnectorCapabilities).mockRejectedValue(new Error('down'));
    renderAs('admin', { connectorOverrides: BC });
    expect(await screen.findByTestId('generic-capabilities-error')).toBeInTheDocument();
    expectPresent(['configure-connector']);
    expectAbsent(GENERIC_OPERATE);
  });
});

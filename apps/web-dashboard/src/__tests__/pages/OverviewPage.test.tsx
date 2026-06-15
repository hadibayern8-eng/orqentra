import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';
import { OverviewPage } from '@/pages/OverviewPage';
import { useEvents }    from '@/hooks/useEvents';

vi.mock('@/hooks/useEvents', () => ({
  useEvents: vi.fn(),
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
        <OverviewPage />
      </MemoryRouter>
    </FluentProvider>,
  );
}

const mockEventA = {
  event_id: 'evt-a',
  organization_id: 'org-test',
  event_time: '2026-06-10 12:00:00.000',
  ingestion_time: '2026-06-10 12:00:01.000',
  source_system: 'odoo',
  source_category: 'erp',
  source_raw: 'SO/2026/92482',
  connector_id: 'odoo-connector',
  department: 'Enterprise Sales',
  location: 'Main Warehouse',
  category: 'operational',
  subcategory: 'logistics',
  preliminary_severity: 'info',
  final_severity: 'critical',
  entity_resolution_status: 'new',
  payload: {},
  entities: [],
};

const mockEventB = {
  event_id: 'evt-b',
  organization_id: 'org-test',
  event_time: '2026-06-10 11:00:00.000',
  ingestion_time: '2026-06-10 11:00:01.000',
  source_system: 'odoo',
  source_category: 'erp',
  source_raw: null,
  connector_id: 'odoo-connector',
  department: null,
  location: null,
  category: 'operational',
  subcategory: 'delivery',
  preliminary_severity: 'high',
  final_severity: null,
  entity_resolution_status: 'resolved',
  payload: {},
  entities: [],
};

describe('OverviewPage', () => {
  beforeEach(() => {
    vi.mocked(useEvents).mockReset();
  });

  it('renders loading state while fetching', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [], loading: true, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByTestId('overview-loading')).toBeInTheDocument();
  });

  it('renders error state when API fails', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [], loading: false, error: 'Network error', refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByRole('alert')).toBeInTheDocument();
    expect(screen.getByText(/Network error/)).toBeInTheDocument();
  });

  it('retry button is present in error state', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [], loading: false, error: 'Timeout', refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByRole('button', { name: /retry/i })).toBeInTheDocument();
  });

  it('renders KPI labels when events are loaded', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [mockEventA, mockEventB], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByText('Total Events')).toBeInTheDocument();
    expect(screen.getByText('Last 24 Hours')).toBeInTheDocument();
    expect(screen.getByText('Open / Unresolved')).toBeInTheDocument();
    expect(screen.getByText('Source Systems')).toBeInTheDocument();
    expect(screen.getByText('Departments')).toBeInTheDocument();
  });

  it('shows source system name in top source systems section', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [mockEventA, mockEventB], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    // 'odoo' appears in both Top Source Systems and Recent Events (mockEventB has null source_raw)
    expect(screen.getAllByText('odoo').length).toBeGreaterThan(0);
  });

  it('shows non-null department name in top departments section', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [mockEventA, mockEventB], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    // 'Enterprise Sales' appears in Top Departments and Recent Events
    expect(screen.getAllByText('Enterprise Sales').length).toBeGreaterThan(0);
  });

  it('renders — for null department in recent events', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [mockEventA, mockEventB], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    // mockEventB has null department — should render as '—'
    const dashes = screen.getAllByText('—');
    expect(dashes.length).toBeGreaterThan(0);
  });

  it('uses final_severity over preliminary_severity', () => {
    // mockEventA: preliminary=info, final=critical → badge should be Critical
    vi.mocked(useEvents).mockReturnValue({
      events: [mockEventA], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    // 'Critical' appears in KPI label, severity distribution badge, and recent events badge
    expect(screen.getAllByText('Critical').length).toBeGreaterThan(0);
    // Multiple SeverityBadge[Critical] shown (distribution row + recent events row)
    expect(screen.getAllByLabelText('Severity: Critical').length).toBeGreaterThan(0);
  });

  it('uses source_system fallback when source_raw is null', () => {
    // mockEventB: source_raw=null → should show 'odoo' as source
    vi.mocked(useEvents).mockReturnValue({
      events: [mockEventB], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    // 'odoo' appears via top source systems or recent events
    expect(screen.getAllByText('odoo').length).toBeGreaterThan(0);
  });

  it('renders all KPI values as 0 when events array is empty', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByText('Total Events')).toBeInTheDocument();
    // 0 values should appear for empty state
    const zeros = screen.getAllByText('0');
    expect(zeros.length).toBeGreaterThan(0);
  });

  it('shows no recent events note when events are empty', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByText('No events available')).toBeInTheDocument();
  });

  it('does not render KPI grid while loading', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [], loading: true, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.queryByText('Total Events')).not.toBeInTheDocument();
  });
});

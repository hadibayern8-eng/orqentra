import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';
import { LiveDashboardPage } from '@/pages/LiveDashboardPage';
import { useEvents }         from '@/hooks/useEvents';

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
        <LiveDashboardPage />
      </MemoryRouter>
    </FluentProvider>,
  );
}

const mockEvent = {
  event_id: 'evt-1',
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
  final_severity: null,
  entity_resolution_status: 'new',
  payload: {},
  entities: [],
};

const noSourceRawEvent = {
  ...mockEvent,
  event_id: 'evt-2',
  source_raw: null,
};

describe('LiveDashboardPage', () => {
  beforeEach(() => {
    vi.mocked(useEvents).mockReset();
  });

  it('renders loading state while fetching', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [], loading: true, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByTestId('live-loading')).toBeInTheDocument();
  });

  it('renders error state when API fails', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [], loading: false, error: 'Connection refused', refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByRole('alert')).toBeInTheDocument();
    expect(screen.getByText(/Connection refused/)).toBeInTheDocument();
  });

  it('renders retry button in error state', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [], loading: false, error: 'Timeout', refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByRole('button', { name: /retry/i })).toBeInTheDocument();
  });

  it('renders empty state when no events', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByText('No events found')).toBeInTheDocument();
  });

  it('renders event row with source_raw', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [mockEvent], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByText('SO/2026/92482')).toBeInTheDocument();
  });

  it('renders department and location from event', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [mockEvent], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByText('Enterprise Sales')).toBeInTheDocument();
    expect(screen.getByText('Main Warehouse')).toBeInTheDocument();
  });

  it('renders severity badge using effectiveSeverity', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [mockEvent], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByLabelText('Severity: Info')).toBeInTheDocument();
  });

  it('renders entity_resolution_status badge', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [mockEvent], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByText('new')).toBeInTheDocument();
  });

  it('renders — for null source_raw (falls back to source_system)', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [noSourceRawEvent], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    // source_raw is null → shows source_system 'odoo'
    expect(screen.getAllByText('odoo').length).toBeGreaterThan(0);
  });

  it('renders — for null department', () => {
    const nullDeptEvent = { ...mockEvent, event_id: 'evt-3', department: null };
    vi.mocked(useEvents).mockReturnValue({
      events: [nullDeptEvent], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    const dashes = screen.getAllByText('—');
    expect(dashes.length).toBeGreaterThan(0);
  });

  it('renders — for null location', () => {
    const nullLocEvent = { ...mockEvent, event_id: 'evt-4', location: null };
    vi.mocked(useEvents).mockReturnValue({
      events: [nullLocEvent], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    const dashes = screen.getAllByText('—');
    expect(dashes.length).toBeGreaterThan(0);
  });

  it('renders a Refresh button', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [mockEvent], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByRole('button', { name: /refresh/i })).toBeInTheDocument();
  });

  it('Refresh button calls refetch', () => {
    const refetch = vi.fn();
    vi.mocked(useEvents).mockReturnValue({
      events: [mockEvent], loading: false, error: null, refetch,
    });
    renderPage();
    fireEvent.click(screen.getByRole('button', { name: /refresh/i }));
    expect(refetch).toHaveBeenCalledOnce();
  });

  it('does not render events table while loading', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [], loading: true, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });

  it('renders _display_title from payload when present', () => {
    const odooEvent = {
      ...mockEvent,
      source_raw: 'S00005',
      payload: { _display_title: 'Sale Order: S00005', _source_record_model: 'sale.order', _source_event_type: 'sale_order_confirmed' },
    };
    vi.mocked(useEvents).mockReturnValue({
      events: [odooEvent], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByText('Sale Order: S00005')).toBeInTheDocument();
  });

  it('falls back to source_raw for non-Odoo events without _display_title', () => {
    const nonOdooEvent = {
      ...mockEvent,
      source_raw: 'SIEM/ALERT/99',
      source_system: 'splunk',
      source_category: 'security',
      payload: {},
    };
    vi.mocked(useEvents).mockReturnValue({
      events: [nonOdooEvent], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByText('SIEM/ALERT/99')).toBeInTheDocument();
  });

  it('renders Ingested column header', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [mockEvent], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByText('Ingested')).toBeInTheDocument();
  });

  it('renders ingestion_time as primary time cell', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [mockEvent], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    // ingestion_time is one second later than event_time
    const cell = screen.getByTestId('ingestion-time');
    expect(cell).toBeInTheDocument();
  });

  it('renders order: label for event_time as secondary muted text', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [mockEvent], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByTitle('Odoo order time')).toBeInTheDocument();
  });
});

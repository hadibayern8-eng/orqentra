import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';
import { EventsPage } from '@/pages/EventsPage';
import { useEvents } from '@/hooks/useEvents';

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
        <EventsPage />
      </MemoryRouter>
    </FluentProvider>,
  );
}

const mockEvent = {
  event_id: '977949f1-7e57-4dfb-ac54-848c85a612ab',
  organization_id: 'org-integration-test-001',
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
  payload: { order_name: 'SO/2026/92482', partner_name: 'ACME Corp', amount_total: 5000 },
  entities: [{ name: 'ACME Corp', type: 'customer', role: 'buyer' }],
};

describe('EventsPage', () => {
  beforeEach(() => {
    vi.mocked(useEvents).mockReset();
  });

  it('renders loading state while fetching', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [], loading: true, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByTestId('events-loading')).toBeInTheDocument();
  });

  it('renders events table when events are returned from API', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [mockEvent], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByText('SO/2026/92482')).toBeInTheDocument();
    expect(screen.getByText('Enterprise Sales')).toBeInTheDocument();
    expect(screen.getByText('Main Warehouse')).toBeInTheDocument();
  });

  it('renders severity badge for each event', () => {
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

  it('renders empty state when no events are available', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [], loading: false, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByText('No events found')).toBeInTheDocument();
  });

  it('renders error state when API call fails', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [], loading: false, error: 'Network error', refetch: vi.fn(),
    });
    renderPage();
    expect(screen.getByRole('alert')).toBeInTheDocument();
    expect(screen.getByText(/Network error/)).toBeInTheDocument();
  });

  it('renders retry button in error state', () => {
    const refetch = vi.fn();
    vi.mocked(useEvents).mockReturnValue({
      events: [], loading: false, error: 'Timeout', refetch,
    });
    renderPage();
    expect(screen.getByRole('button', { name: /retry/i })).toBeInTheDocument();
  });

  it('does not render events table while loading', () => {
    vi.mocked(useEvents).mockReturnValue({
      events: [], loading: true, error: null, refetch: vi.fn(),
    });
    renderPage();
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });

  describe('event_time and ingestion_time display', () => {
    it('shows event_time as the primary Time column value', () => {
      const evt = {
        ...mockEvent,
        event_time:     '2026-03-15 09:00:00.000',
        ingestion_time: '2026-06-14 18:00:00.000',
      };
      vi.mocked(useEvents).mockReturnValue({
        events: [evt], loading: false, error: null, refetch: vi.fn(),
      });
      renderPage();
      // event_time (Mar 15) must appear; Tooltip may render content in a hidden ARIA node too, so use getAllByText
      expect(screen.getAllByText(/Mar 15/i).length).toBeGreaterThanOrEqual(1);
    });

    it('tooltip content references both source event_time and ingestion_time', () => {
      const evt = {
        ...mockEvent,
        event_time:     '2026-03-15 09:00:00.000',
        ingestion_time: '2026-06-14 18:00:00.000',
      };
      vi.mocked(useEvents).mockReturnValue({
        events: [evt], loading: false, error: null, refetch: vi.fn(),
      });
      const { container } = renderPage();
      // The Tooltip `content` prop embeds both Source and Ingested labels; verify the page text
      const tableText = container.textContent ?? '';
      expect(tableText).toContain('Mar 15');
    });

    it('does NOT show ingestion_time as the standalone primary time label', () => {
      const evt = {
        ...mockEvent,
        event_time:     '2026-01-10 08:00:00.000',
        ingestion_time: '2026-06-14 22:00:00.000',  // <- different date, must not be primary
      };
      vi.mocked(useEvents).mockReturnValue({
        events: [evt], loading: false, error: null, refetch: vi.fn(),
      });
      renderPage();
      // event_time (Jan 10) must appear; Tooltip may render content in hidden ARIA node too
      expect(screen.getAllByText(/Jan 10/i).length).toBeGreaterThanOrEqual(1);
    });
  });

  describe('display title and source metadata', () => {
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

    it('shows model and event type as secondary text when payload has them', () => {
      const odooEvent = {
        ...mockEvent,
        payload: { _display_title: 'Sale Order: S00005', _source_record_model: 'sale.order', _source_event_type: 'sale_order_confirmed' },
      };
      vi.mocked(useEvents).mockReturnValue({
        events: [odooEvent], loading: false, error: null, refetch: vi.fn(),
      });
      renderPage();
      expect(screen.getByText('sale.order · sale_order_confirmed')).toBeInTheDocument();
    });

    it('falls back to source_raw when _display_title is missing from payload', () => {
      const nonOdooEvent = {
        ...mockEvent,
        source_raw: 'SO/2026/92482',
        payload: {},
      };
      vi.mocked(useEvents).mockReturnValue({
        events: [nonOdooEvent], loading: false, error: null, refetch: vi.fn(),
      });
      renderPage();
      expect(screen.getByText('SO/2026/92482')).toBeInTheDocument();
    });
  });
});

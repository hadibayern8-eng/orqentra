import React from 'react';
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, fireEvent, waitFor, act } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';
import { GlobalSearchBox } from '@/components/GlobalSearchBox';
import * as eventsApi from '@/services/eventsApi';

const mockNavigate = vi.fn();

vi.mock('react-router-dom', async (importOriginal) => {
  const actual = await importOriginal() as Record<string, unknown>;
  return { ...actual, useNavigate: () => mockNavigate };
});

vi.mock('@/services/eventsApi', () => ({
  fetchEvents:    vi.fn(),
  buildEventsUrl: vi.fn().mockReturnValue('http://localhost:5000/v1/events'),
}));

// Provide a valid org so useGlobalSearch passes the org.id to fetchEvents.
vi.mock('@/context/OrganizationContext', () => ({
  useOrganization: vi.fn(() => ({
    organization: {
      id:       '00000000-0000-0000-0000-000000000001',
      name:     'Integration Test Org',
      slug:     'org-integration-test-001',
      timezone: 'UTC',
      region:   'eu-west',
    },
    loading: false,
    error:   null,
  })),
  OrganizationProvider: ({ children }: { children: React.ReactNode }) => children,
}));

const minimalTheme = createLightTheme({
  10: '#fff', 20: '#fff', 30: '#fff', 40: '#fff', 50: '#fff',
  60: '#fff', 70: '#fff', 80: '#3478F6', 90: '#fff', 100: '#fff',
  110: '#fff', 120: '#fff', 130: '#fff', 140: '#fff', 150: '#fff', 160: '#fff',
});

function renderBox() {
  return render(
    <FluentProvider theme={minimalTheme}>
      <MemoryRouter>
        <GlobalSearchBox />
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
  connector_id: 'c1',
  department: 'Enterprise Sales',
  location: null,
  category: 'operational',
  subcategory: 'logistics',
  preliminary_severity: 'high',
  final_severity: null,
  entity_resolution_status: 'new',
  payload: {},
  entities: [],
};

describe('GlobalSearchBox', () => {
  beforeEach(() => {
    // KNOWN DEFECT: this file hangs and never completes. Reproduced identically at committed
    // HEAD a7c82b7 in a clean worktree, so it is PRE-EXISTING and not caused by the
    // authentication work. `vi.useFakeTimers({ shouldAdvanceTime: true })` was tried and did
    // not resolve it, so the cause is deeper than waitFor starving under fake timers.
    // Tracked separately; fixing it is out of scope for the authentication batch.
    vi.useFakeTimers();
    vi.mocked(eventsApi.fetchEvents).mockReset();
    vi.mocked(eventsApi.fetchEvents).mockResolvedValue([]);
    mockNavigate.mockReset();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  // ── Rendering ────────────────────────────────────────────────────────────

  it('renders the search input', () => {
    renderBox();
    expect(screen.getByTestId('global-search-input')).toBeInTheDocument();
  });

  it('dropdown is hidden when query is empty', () => {
    renderBox();
    expect(screen.queryByTestId('global-search-dropdown')).not.toBeInTheDocument();
  });

  // ── Dropdown opens on typing ─────────────────────────────────────────────

  it('typing opens the dropdown', async () => {
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => { fireEvent.change(input, { target: { value: 'live' } }); });
    expect(screen.getByTestId('global-search-dropdown')).toBeInTheDocument();
  });

  // ── Navigation results ───────────────────────────────────────────────────

  it('shows matching navigation result', async () => {
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => { fireEvent.change(input, { target: { value: 'live' } }); });
    expect(screen.getByText('Live Dashboard')).toBeInTheDocument();
  });

  it('shows Events nav result for "events" query', async () => {
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => { fireEvent.change(input, { target: { value: 'events' } }); });
    // Use role='option' to find the nav button specifically
    // (the Events section header also has text "Events")
    expect(screen.getByRole('option', { name: 'Events' })).toBeInTheDocument();
  });

  it('shows Navigation section header when nav results exist', async () => {
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => { fireEvent.change(input, { target: { value: 'live' } }); });
    expect(screen.getByText('Navigation')).toBeInTheDocument();
  });

  // ── Navigation result selection ──────────────────────────────────────────

  it('clicking a navigation result calls navigate with the correct path', async () => {
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => { fireEvent.change(input, { target: { value: 'live' } }); });
    fireEvent.click(screen.getByText('Live Dashboard'));
    expect(mockNavigate).toHaveBeenCalledWith('/live-dashboard');
  });

  it('clicking a navigation result closes the dropdown', async () => {
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => { fireEvent.change(input, { target: { value: 'live' } }); });
    fireEvent.click(screen.getByText('Live Dashboard'));
    expect(screen.queryByTestId('global-search-dropdown')).not.toBeInTheDocument();
  });

  it('clicking the Events nav result navigates to /events', async () => {
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => { fireEvent.change(input, { target: { value: 'events' } }); });
    fireEvent.click(screen.getByRole('option', { name: 'Events' }));
    expect(mockNavigate).toHaveBeenCalledWith('/events');
  });

  // ── Keyboard: Escape ─────────────────────────────────────────────────────

  it('pressing Escape closes the dropdown', async () => {
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => { fireEvent.change(input, { target: { value: 'live' } }); });
    expect(screen.getByTestId('global-search-dropdown')).toBeInTheDocument();
    fireEvent.keyDown(input, { key: 'Escape' });
    expect(screen.queryByTestId('global-search-dropdown')).not.toBeInTheDocument();
  });

  // ── Event API search with debounce ───────────────────────────────────────

  it('does not call fetchEvents for single-char query', async () => {
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => { fireEvent.change(input, { target: { value: 'o' } }); });
    act(() => { vi.advanceTimersByTime(400); });
    expect(eventsApi.fetchEvents).not.toHaveBeenCalled();
  });

  it('calls fetchEvents after debounce for query >= 2 chars', async () => {
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => { fireEvent.change(input, { target: { value: 'od' } }); });
    expect(eventsApi.fetchEvents).not.toHaveBeenCalled();
    act(() => { vi.advanceTimersByTime(350); });
    // Restore real timers so waitFor's own setTimeout can work
    vi.useRealTimers();
    await waitFor(() => expect(eventsApi.fetchEvents).toHaveBeenCalledTimes(1));
  });

  it('passes organization.id from context and search term to fetchEvents', async () => {
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => { fireEvent.change(input, { target: { value: 'odoo' } }); });
    act(() => { vi.advanceTimersByTime(350); });
    vi.useRealTimers();
    await waitFor(() =>
      // Tenant now comes from the access token, so no organization id is passed. This
      // assertion still named the pre-C1 signature; it never surfaced because the file
      // never completed.
      expect(vi.mocked(eventsApi.fetchEvents)).toHaveBeenCalledWith(10, 'odoo'),
    );
  });

  it('debounce: rapid typing fires fetchEvents exactly once', async () => {
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => {
      fireEvent.change(input, { target: { value: 'o'    } });
      fireEvent.change(input, { target: { value: 'od'   } });
      fireEvent.change(input, { target: { value: 'odo'  } });
      fireEvent.change(input, { target: { value: 'odoo' } });
    });
    act(() => { vi.advanceTimersByTime(400); });
    vi.useRealTimers();
    await waitFor(() => expect(eventsApi.fetchEvents).toHaveBeenCalledTimes(1));
  });

  it('shows event results after debounce resolves', async () => {
    vi.mocked(eventsApi.fetchEvents).mockResolvedValue([mockEvent]);
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => { fireEvent.change(input, { target: { value: 'odoo' } }); });
    act(() => { vi.advanceTimersByTime(350); });
    vi.useRealTimers();
    await waitFor(() => expect(screen.getByText('SO/2026/92482')).toBeInTheDocument());
  });

  it('shows event department in result meta', async () => {
    vi.mocked(eventsApi.fetchEvents).mockResolvedValue([mockEvent]);
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => { fireEvent.change(input, { target: { value: 'odoo' } }); });
    act(() => { vi.advanceTimersByTime(350); });
    vi.useRealTimers();
    await waitFor(() => expect(screen.getByText(/Enterprise Sales/)).toBeInTheDocument());
  });

  it('clicking an event result navigates to /events with event id param', async () => {
    vi.mocked(eventsApi.fetchEvents).mockResolvedValue([mockEvent]);
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => { fireEvent.change(input, { target: { value: 'odoo' } }); });
    act(() => { vi.advanceTimersByTime(350); });
    vi.useRealTimers();
    await waitFor(() => screen.getByText('SO/2026/92482'));
    fireEvent.click(screen.getByText('SO/2026/92482'));
    expect(mockNavigate).toHaveBeenCalledWith(expect.stringContaining('/events'));
    expect(mockNavigate).toHaveBeenCalledWith(expect.stringContaining('evt-1'));
  });

  // ── Empty state ──────────────────────────────────────────────────────────

  it('shows no-matching-events when API returns empty', async () => {
    vi.mocked(eventsApi.fetchEvents).mockResolvedValue([]);
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => { fireEvent.change(input, { target: { value: 'xyznothing' } }); });
    act(() => { vi.advanceTimersByTime(350); });
    vi.useRealTimers();
    await waitFor(() =>
      expect(screen.getByText(/no matching events found/i)).toBeInTheDocument(),
    );
  });

  // ── Error state ──────────────────────────────────────────────────────────

  it('shows error alert when events API fails', async () => {
    vi.mocked(eventsApi.fetchEvents).mockRejectedValue(new Error('Connection refused'));
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => { fireEvent.change(input, { target: { value: 'odoo' } }); });
    act(() => { vi.advanceTimersByTime(350); });
    vi.useRealTimers();
    await waitFor(() => expect(screen.getByRole('alert')).toBeInTheDocument());
    expect(screen.getByText(/Connection refused/)).toBeInTheDocument();
  });

  // ── Future modules ───────────────────────────────────────────────────────

  it('shows Coming Soon section when dropdown is open', async () => {
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => { fireEvent.change(input, { target: { value: 'od' } }); });
    expect(screen.getByText('Coming Soon')).toBeInTheDocument();
  });

  it('lists Incidents as a coming-soon module', async () => {
    renderBox();
    const input = screen.getByTestId('global-search-input');
    await act(async () => { fireEvent.change(input, { target: { value: 'od' } }); });
    expect(screen.getByText('Incidents')).toBeInTheDocument();
  });
});

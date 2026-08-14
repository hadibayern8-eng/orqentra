import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';
import { PlatformHealthPage } from '@/pages/PlatformHealthPage';
import * as api from '@/services/platformHealthApi';
import type { PlatformHealth } from '@/services/platformHealthApi';

vi.mock('@/services/platformHealthApi', async (importOriginal) => {
  const actual = await importOriginal<typeof api>();
  return { ...actual, fetchPlatformHealth: vi.fn() };
});

const theme = createLightTheme({
  10: '#001526', 20: '#00243d', 30: '#003354', 40: '#00426b', 50: '#005182',
  60: '#006099', 70: '#0070b0', 80: '#007fc7', 90: '#1a8ed0', 100: '#339dd8',
  110: '#4dabe0', 120: '#66bae8', 130: '#80c8f0', 140: '#99d7f7', 150: '#b3e5ff', 160: '#cceeff',
});

function renderPage() {
  return render(
    <FluentProvider theme={theme}>
      <MemoryRouter>
        <PlatformHealthPage />
      </MemoryRouter>
    </FluentProvider>,
  );
}

/** Ingest deliberately carries NULL consumer fields - it has no Kafka consumer group. */
function buildHealth(overrides: Partial<PlatformHealth> = {}): PlatformHealth {
  return {
    overall: 'healthy',
    checked_at: '2026-08-14T09:00:00.000Z',
    infrastructure: [
      { component: 'postgres', status: 'healthy', latency_ms: 3, reason: null },
      { component: 'vault', status: 'healthy', latency_ms: 1, reason: null },
      { component: 'clickhouse', status: 'healthy', latency_ms: 8, reason: null },
      { component: 'kafka', status: 'healthy', latency_ms: null, reason: null },
      { component: 'redis', status: 'healthy', latency_ms: null, reason: null },
    ],
    pipeline: [
      { stage: 'ingest', status: 'healthy', service_reachable: true, consumer_group: null, active_members: null, lag: null, last_processed_at: null, freshness: 'idle', reason: null },
      { stage: 'validate', status: 'healthy', service_reachable: true, consumer_group: 'orqentra-validate', active_members: 1, lag: 0, last_processed_at: null, freshness: 'idle', reason: null },
      { stage: 'resolve', status: 'healthy', service_reachable: true, consumer_group: 'orqentra-resolve', active_members: 1, lag: 0, last_processed_at: null, freshness: 'idle', reason: null },
      { stage: 'classify', status: 'healthy', service_reachable: true, consumer_group: 'orqentra-classify', active_members: 1, lag: 0, last_processed_at: null, freshness: 'idle', reason: null },
      { stage: 'enrich', status: 'healthy', service_reachable: true, consumer_group: 'orqentra-enrich', active_members: 1, lag: 0, last_processed_at: null, freshness: 'idle', reason: null },
      { stage: 'store', status: 'healthy', service_reachable: true, consumer_group: 'orqentra-store-normalized', active_members: 1, lag: 0, last_processed_at: null, freshness: 'idle', reason: null },
    ],
    ...overrides,
  };
}

describe('PlatformHealthPage', () => {
  beforeEach(() => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    vi.mocked(api.fetchPlatformHealth).mockReset();
  });
  afterEach(() => {
    vi.clearAllTimers();
    vi.useRealTimers();
  });

  it('renders overall healthy', async () => {
    vi.mocked(api.fetchPlatformHealth).mockResolvedValue(buildHealth());
    renderPage();
    await waitFor(() => expect(screen.getAllByText('healthy').length).toBeGreaterThan(0));
  });

  it('renders overall degraded', async () => {
    vi.mocked(api.fetchPlatformHealth).mockResolvedValue(buildHealth({ overall: 'degraded' }));
    renderPage();
    await waitFor(() => expect(screen.getAllByText('degraded').length).toBeGreaterThan(0));
  });

  it('renders overall down', async () => {
    vi.mocked(api.fetchPlatformHealth).mockResolvedValue(buildHealth({ overall: 'down' }));
    renderPage();
    await waitFor(() => expect(screen.getAllByText('down').length).toBeGreaterThan(0));
  });

  it('renders every infrastructure component', async () => {
    vi.mocked(api.fetchPlatformHealth).mockResolvedValue(buildHealth());
    renderPage();
    for (const c of ['postgres', 'vault', 'clickhouse', 'kafka', 'redis']) {
      await waitFor(() => expect(screen.getByText(c)).toBeInTheDocument());
    }
  });

  it('renders all six pipeline stages in true data-flow order', async () => {
    vi.mocked(api.fetchPlatformHealth).mockResolvedValue(buildHealth());
    const { container } = renderPage();

    await waitFor(() => expect(screen.getByText('store')).toBeInTheDocument());

    const text = container.textContent ?? '';
    const order = ['ingest', 'validate', 'resolve', 'classify', 'enrich', 'store']
      .map((s) => text.indexOf(s));
    for (let i = 1; i < order.length; i++) {
      expect(order[i]).toBeGreaterThan(order[i - 1]);
    }
  });

  it('shows a dash for ingest consumer metrics and never a fabricated zero', async () => {
    vi.mocked(api.fetchPlatformHealth).mockResolvedValue(buildHealth());
    const { container } = renderPage();

    await waitFor(() => expect(screen.getByText('ingest')).toBeInTheDocument());

    const ingestRow = Array.from(container.querySelectorAll('tr'))
      .find((r) => r.textContent?.startsWith('ingest'));
    expect(ingestRow).toBeDefined();
    // The row must not present "0" consumers/lag for a stage that has no consumer group.
    expect(ingestRow!.textContent).toContain('—');
    expect(ingestRow!.textContent).not.toMatch(/\b0\b/);
  });

  it('displays real consumer metrics for the five consumer stages', async () => {
    const health = buildHealth();
    health.pipeline[1].active_members = 2;
    health.pipeline[1].lag = 42;
    vi.mocked(api.fetchPlatformHealth).mockResolvedValue(health);

    const { container } = renderPage();
    await waitFor(() => expect(screen.getByText('validate')).toBeInTheDocument());

    const row = Array.from(container.querySelectorAll('tr'))
      .find((r) => r.textContent?.startsWith('validate'));
    expect(row!.textContent).toContain('2');
    expect(row!.textContent).toContain('42');
  });

  it('shows a safe human-readable degraded reason', async () => {
    const health = buildHealth({ overall: 'degraded' });
    health.pipeline[1].status = 'down';
    health.pipeline[1].active_members = 0;
    health.pipeline[1].reason = 'no_active_consumer';
    vi.mocked(api.fetchPlatformHealth).mockResolvedValue(health);

    renderPage();
    await waitFor(() =>
      expect(screen.getByText('No active consumer in the group')).toBeInTheDocument());
  });

  it('renders the restricted state on 401/403 without leaking data', async () => {
    vi.mocked(api.fetchPlatformHealth).mockRejectedValue(new api.PlatformAccessDeniedError());
    renderPage();

    await waitFor(() =>
      expect(screen.getByText(/restricted to platform operators/i)).toBeInTheDocument());
    expect(screen.queryByText('postgres')).not.toBeInTheDocument();
  });

  it('polls on an interval and clears the timer on unmount (no runaway timers)', async () => {
    vi.mocked(api.fetchPlatformHealth).mockResolvedValue(buildHealth());
    const { unmount } = renderPage();

    await waitFor(() => expect(api.fetchPlatformHealth).toHaveBeenCalledTimes(1));

    await vi.advanceTimersByTimeAsync(20_000);
    await waitFor(() => expect(api.fetchPlatformHealth).toHaveBeenCalledTimes(2));

    unmount();
    const afterUnmount = vi.mocked(api.fetchPlatformHealth).mock.calls.length;
    await vi.advanceTimersByTimeAsync(60_000);
    expect(vi.mocked(api.fetchPlatformHealth).mock.calls.length).toBe(afterUnmount);
  });
});

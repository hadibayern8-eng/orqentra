import { describe, it, expect, vi, afterEach } from 'vitest';
import {
  buildConnectorsUrl, fetchConnectors,
  configureOdooConnector, testOdooConnection, syncNowOdoo, getSyncHistoryOdoo,
} from '@/services/connectorsApi';

describe('buildConnectorsUrl', () => {
  it('includes /v1/connectors path', () => {
    const url = buildConnectorsUrl('http://localhost:5000', 'org-test');
    expect(url).toContain('/v1/connectors');
  });

  it('includes organization_id query param', () => {
    const url = buildConnectorsUrl('http://localhost:5000', 'org-abc');
    expect(url).toContain('organization_id=org-abc');
  });

  it('uses provided apiUrl as base', () => {
    const url = buildConnectorsUrl('http://api.example.com', 'org-xyz');
    expect(url).toMatch(/^http:\/\/api\.example\.com/);
  });

  it('does not include credential_ref in URL params', () => {
    const url = buildConnectorsUrl('http://localhost:5000', 'org-test');
    expect(url).not.toContain('credential_ref');
    expect(url).not.toContain('vault');
  });
});

describe('fetchConnectors', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('returns data array from a successful response', async () => {
    const mockData = [{ connector_id: 'c1', source_system: 'odoo' }];
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({ data: mockData }),
    }));

    const result = await fetchConnectors('org-test', 'http://localhost:5000');
    expect(result).toEqual(mockData);
  });

  it('calls the correct URL with organization_id', async () => {
    const spy = vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({ data: [] }),
    });
    vi.stubGlobal('fetch', spy);

    await fetchConnectors('org-xyz-001', 'http://localhost:5000');
    expect(spy).toHaveBeenCalledWith(expect.stringContaining('organization_id=org-xyz-001'));
  });

  it('throws when the API returns a non-ok status', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({ ok: false, status: 500 }));
    await expect(fetchConnectors('org-test', 'http://localhost:5000')).rejects.toThrow('500');
  });

  it('returns empty array when data is absent from response', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({}),
    }));
    const result = await fetchConnectors('org-test', 'http://localhost:5000');
    expect(result).toEqual([]);
  });
});

// ── configureOdooConnector ─────────────────────────────────────────────────

describe('configureOdooConnector', () => {
  afterEach(() => { vi.unstubAllGlobals(); });

  it('POSTs to /v1/connectors/odoo/configure with organization_id', async () => {
    const spy = vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({ data: { connector_id: 'c1' } }),
    });
    vi.stubGlobal('fetch', spy);

    await configureOdooConnector(
      { url: 'https://odoo.example.com', database: 'db', username: 'admin', api_key: 'key' },
      'org-test',
      'http://localhost:5000',
    );

    const [url, opts] = spy.mock.calls[0] as [string, RequestInit];
    expect(url).toContain('/v1/connectors/odoo/configure');
    expect(url).toContain('organization_id=org-test');
    expect(opts.method).toBe('POST');
  });

  it('does not include api_key in URL', async () => {
    const spy = vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({ data: { connector_id: 'c1' } }),
    });
    vi.stubGlobal('fetch', spy);

    await configureOdooConnector(
      { url: 'https://odoo.example.com', database: 'db', username: 'admin', api_key: 'sensitive' },
      'org-test',
      'http://localhost:5000',
    );

    const [url] = spy.mock.calls[0] as [string];
    expect(url).not.toContain('sensitive');
  });

  it('throws when response is not ok', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({ ok: false, status: 422 }));
    await expect(
      configureOdooConnector(
        { url: 'u', database: 'd', username: 'a', api_key: 'k' },
        'org-test', 'http://localhost:5000',
      ),
    ).rejects.toThrow('422');
  });
});

// ── testOdooConnection ─────────────────────────────────────────────────────

describe('testOdooConnection', () => {
  afterEach(() => { vi.unstubAllGlobals(); });

  it('POSTs to /v1/connectors/odoo/test-connection with organization_id', async () => {
    const spy = vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({ data: { success: true, message: 'ok', checked_at: '', mock_mode: true } }),
    });
    vi.stubGlobal('fetch', spy);

    await testOdooConnection('org-test', 'http://localhost:5000');

    const [url, opts] = spy.mock.calls[0] as [string, RequestInit];
    expect(url).toContain('/v1/connectors/odoo/test-connection');
    expect(url).toContain('organization_id=org-test');
    expect(opts.method).toBe('POST');
  });

  it('returns OdooTestResult with mock_mode field', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({
        data: { success: true, message: 'ok', checked_at: '2026-01-01T00:00:00Z', mock_mode: true },
      }),
    }));
    const result = await testOdooConnection('org-test', 'http://localhost:5000');
    expect(result.mock_mode).toBe(true);
    expect(result.success).toBe(true);
  });
});

// ── syncNowOdoo ────────────────────────────────────────────────────────────

describe('syncNowOdoo', () => {
  afterEach(() => { vi.unstubAllGlobals(); });

  it('POSTs to /v1/connectors/odoo/sync-now with organization_id', async () => {
    const spy = vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({
        data: { events_dispatched: 3, sync_mode: 'mock', completed_at: '', error: null },
      }),
    });
    vi.stubGlobal('fetch', spy);

    await syncNowOdoo('org-test', 'http://localhost:5000');

    const [url, opts] = spy.mock.calls[0] as [string, RequestInit];
    expect(url).toContain('/v1/connectors/odoo/sync-now');
    expect(url).toContain('organization_id=org-test');
    expect(opts.method).toBe('POST');
  });

  it('returns OdooSyncResult with events_dispatched', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({
        data: {
          events_dispatched: 3, sync_mode: 'mock',
          completed_at: '2026-01-01T00:00:00Z',
          records_fetched: 3, failed_records: 0, error: null,
        },
      }),
    }));
    const result = await syncNowOdoo('org-test', 'http://localhost:5000');
    expect(result.events_dispatched).toBe(3);
    expect(result.sync_mode).toBe('mock');
  });

  it('returns records_fetched and failed_records from real mode response', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({
        data: {
          events_dispatched: 2, sync_mode: 'real',
          completed_at: '2026-01-01T00:00:00Z',
          records_fetched: 3, failed_records: 1, error: null,
        },
      }),
    }));
    const result = await syncNowOdoo('org-test', 'http://localhost:5000');
    expect(result.records_fetched).toBe(3);
    expect(result.failed_records).toBe(1);
  });

  it('returns duplicates_skipped from response', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({
        data: {
          sync_run_id: 'run-001',
          events_dispatched: 0, sync_mode: 'mock', status: 'success',
          completed_at: '2026-01-01T00:00:00Z',
          records_fetched: 3, duplicates_skipped: 3, failed_records: 0, error: null,
        },
      }),
    }));
    const result = await syncNowOdoo('org-test', 'http://localhost:5000');
    expect(result.duplicates_skipped).toBe(3);
  });
});

// ── syncNowOdoo — multi-model results ────────────────────────────────────────

describe('syncNowOdoo — multi-model sync results', () => {
  afterEach(() => { vi.unstubAllGlobals(); });

  it('returns models array when API includes per-model results', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({
        data: {
          sync_run_id: 'run-mm-001',
          events_dispatched: 10, sync_mode: 'real', status: 'success',
          completed_at: '2026-06-13T10:00:00Z',
          records_fetched: 10, duplicates_skipped: 0, failed_records: 0,
          error: null,
          models: [
            { model: 'sale.order', records_fetched: 5, events_dispatched: 5, duplicates_skipped: 0, failed_records: 0, status: 'success' },
            { model: 'res.partner', records_fetched: 5, events_dispatched: 5, duplicates_skipped: 0, failed_records: 0, status: 'success' },
          ],
        },
      }),
    }));
    const result = await syncNowOdoo('org-test', 'http://localhost:5000');
    expect(result.models).toHaveLength(2);
    expect(result.models![0].model).toBe('sale.order');
    expect(result.models![1].model).toBe('res.partner');
  });

  it('returns warnings array when API includes fallback warning', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({
        data: {
          sync_run_id: 'run-fw-001',
          events_dispatched: 3, sync_mode: 'real', status: 'success',
          completed_at: '2026-06-13T10:00:00Z', error: null,
          warnings: ['No discovery snapshot found. Falling back to sale.order only.'],
        },
      }),
    }));
    const result = await syncNowOdoo('org-test', 'http://localhost:5000');
    expect(result.warnings).toHaveLength(1);
    expect(result.warnings![0]).toContain('Falling back');
  });

  it('returns skipped_models when some models had no adapter', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({
        data: {
          sync_run_id: 'run-sk-001',
          events_dispatched: 2, sync_mode: 'real', status: 'success',
          completed_at: '2026-06-13T10:00:00Z', error: null,
          skipped_models: [{ model: 'custom.widget', reason: 'no_adapter' }],
        },
      }),
    }));
    const result = await syncNowOdoo('org-test', 'http://localhost:5000');
    expect(result.skipped_models).toHaveLength(1);
    expect(result.skipped_models![0].reason).toBe('no_adapter');
  });

  it('handles absent models field gracefully (null/undefined)', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({
        data: {
          sync_run_id: 'run-nm-001',
          events_dispatched: 3, sync_mode: 'mock', status: 'success',
          completed_at: '2026-06-13T10:00:00Z', error: null,
        },
      }),
    }));
    const result = await syncNowOdoo('org-test', 'http://localhost:5000');
    expect(result.models == null).toBe(true);
    expect(result.warnings == null).toBe(true);
    expect(result.skipped_models == null).toBe(true);
  });

  it('per-model result status reflects partial_success when some records failed', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({
        data: {
          sync_run_id: 'run-ps-001',
          events_dispatched: 4, sync_mode: 'real', status: 'partial_success',
          completed_at: '2026-06-13T10:00:00Z', error: null,
          models: [
            { model: 'account.move', records_fetched: 5, events_dispatched: 4, duplicates_skipped: 0, failed_records: 1, status: 'partial_success' },
          ],
        },
      }),
    }));
    const result = await syncNowOdoo('org-test', 'http://localhost:5000');
    expect(result.models![0].status).toBe('partial_success');
    expect(result.models![0].failed_records).toBe(1);
  });
});

// ── getSyncHistoryOdoo ─────────────────────────────────────────────────────

describe('getSyncHistoryOdoo', () => {
  afterEach(() => { vi.unstubAllGlobals(); });

  it('GETs /v1/connectors/odoo/sync-history with organization_id', async () => {
    const spy = vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({ data: [] }),
    });
    vi.stubGlobal('fetch', spy);

    await getSyncHistoryOdoo('org-test', 'http://localhost:5000');

    const [url] = spy.mock.calls[0] as [string];
    expect(url).toContain('/v1/connectors/odoo/sync-history');
    expect(url).toContain('organization_id=org-test');
  });

  it('returns empty array when data is empty', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({ data: [] }),
    }));
    const result = await getSyncHistoryOdoo('org-test', 'http://localhost:5000');
    expect(result).toEqual([]);
  });

  it('returns array of sync runs', async () => {
    const mockRun = {
      sync_run_id: 'aaa-001',
      connector_id: 'ccc-001',
      organization_id: 'org-test',
      mode: 'mock',
      started_at: '2026-06-12T10:00:00Z',
      finished_at: '2026-06-12T10:00:05Z',
      status: 'success',
      records_fetched: 3,
      events_dispatched: 3,
      duplicates_skipped: 0,
      failed_records: 0,
      error_message: null,
    };
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({ data: [mockRun] }),
    }));
    const result = await getSyncHistoryOdoo('org-test', 'http://localhost:5000');
    expect(result).toHaveLength(1);
    expect(result[0].sync_run_id).toBe('aaa-001');
    expect(result[0].duplicates_skipped).toBe(0);
  });

  it('returns empty array when data key is absent', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({}),
    }));
    const result = await getSyncHistoryOdoo('org-test', 'http://localhost:5000');
    expect(result).toEqual([]);
  });

  it('throws when response is not ok', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({ ok: false, status: 400 }));
    await expect(getSyncHistoryOdoo('org-test', 'http://localhost:5000')).rejects.toThrow('400');
  });

  it('does not include credential_ref or api_key in request URL', async () => {
    const spy = vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({ data: [] }),
    });
    vi.stubGlobal('fetch', spy);
    await getSyncHistoryOdoo('org-test', 'http://localhost:5000');
    const [url] = spy.mock.calls[0] as [string];
    expect(url).not.toContain('api_key');
    expect(url).not.toContain('vault');
    expect(url).not.toContain('credential_ref');
  });
});

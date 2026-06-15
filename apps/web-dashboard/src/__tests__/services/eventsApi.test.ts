import { describe, it, expect, vi, afterEach } from 'vitest';
import { buildEventsUrl, fetchEvents } from '@/services/eventsApi';

describe('buildEventsUrl', () => {
  it('includes /v1/events path', () => {
    const url = buildEventsUrl('http://localhost:5000', 'org-test', 10);
    expect(url).toContain('/v1/events');
  });

  it('includes organization_id query param', () => {
    const url = buildEventsUrl('http://localhost:5000', 'org-abc', 10);
    expect(url).toContain('organization_id=org-abc');
  });

  it('includes limit query param', () => {
    const url = buildEventsUrl('http://localhost:5000', 'org-test', 25);
    expect(url).toContain('limit=25');
  });

  it('uses provided apiUrl as base', () => {
    const url = buildEventsUrl('http://api.example.com', 'org-xyz', 5);
    expect(url).toMatch(/^http:\/\/api\.example\.com/);
  });

  // ── search param ─────────────────────────────────────────────────────────

  it('includes search param when provided', () => {
    const url = buildEventsUrl('http://api.test', 'org-1', 10, 'odoo');
    expect(url).toContain('search=odoo');
  });

  it('includes organization_id even when search is provided', () => {
    const url = buildEventsUrl('http://api.test', 'org-xyz', 10, 'odoo');
    expect(url).toContain('organization_id=org-xyz');
    expect(url).toContain('search=odoo');
  });

  it('omits search param when not provided', () => {
    const url = buildEventsUrl('http://api.test', 'org-1', 10);
    expect(url).not.toContain('search');
  });

  it('omits search param when empty string', () => {
    const url = buildEventsUrl('http://api.test', 'org-1', 10, '');
    expect(url).not.toContain('search');
  });

  it('omits search param when whitespace only', () => {
    const url = buildEventsUrl('http://api.test', 'org-1', 10, '   ');
    expect(url).not.toContain('search');
  });

  it('trims whitespace from search term', () => {
    const url = buildEventsUrl('http://api.test', 'org-1', 10, '  odoo  ');
    expect(url).toContain('search=odoo');
  });
});

describe('fetchEvents', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('returns data array from a successful response', async () => {
    const mockData = [{ event_id: 'evt-1', source_system: 'odoo' }];
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({ data: mockData }),
    }));

    const result = await fetchEvents('org-test', 10, 'http://localhost:5000');
    expect(result).toEqual(mockData);
  });

  it('calls the correct URL', async () => {
    const spy = vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({ data: [] }),
    });
    vi.stubGlobal('fetch', spy);

    await fetchEvents('org-test-001', 10, 'http://localhost:5000');
    expect(spy).toHaveBeenCalledWith(expect.stringContaining('organization_id=org-test-001'));
  });

  it('throws when the API returns a non-ok status', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({ ok: false, status: 500 }));
    await expect(fetchEvents('org-test', 10, 'http://localhost:5000')).rejects.toThrow('500');
  });

  it('returns empty array when data is absent from response', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: true,
      json: () => Promise.resolve({}),
    }));
    const result = await fetchEvents('org-test', 10, 'http://localhost:5000');
    expect(result).toEqual([]);
  });
});

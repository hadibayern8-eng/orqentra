import { describe, it, expect, vi, afterEach, beforeEach } from 'vitest';
import { buildEventsPath, fetchEvents } from '@/services/eventsApi';
import { setAccessToken, clearAccessToken } from '@/auth/accessTokenStore';
import { resetRefreshCoordinatorForTests } from '@/auth/apiClient';

/**
 * These assertions are the inverse of the old ones. The previous suite asserted that
 * `organization_id` WAS present in the URL; the tenant is now resolved server-side from the
 * access token, so its presence would be a regression.
 */
describe('buildEventsPath', () => {
  it('targets the /v1/events endpoint', () => {
    expect(buildEventsPath(10)).toContain('/v1/events');
  });

  it('never includes an organization_id tenant parameter', () => {
    expect(buildEventsPath(10)).not.toContain('organization_id');
    expect(buildEventsPath(10, 'odoo')).not.toContain('organization_id');
  });

  it('includes the limit', () => {
    expect(buildEventsPath(25)).toContain('limit=25');
  });

  it('includes a trimmed search term when provided', () => {
    expect(buildEventsPath(10, '  odoo  ')).toContain('search=odoo');
  });

  it.each([undefined, '', '   '])('omits search when given %p', (term) => {
    expect(buildEventsPath(10, term)).not.toContain('search');
  });
});

describe('fetchEvents', () => {
  beforeEach(() => {
    resetRefreshCoordinatorForTests();
    clearAccessToken();
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    clearAccessToken();
  });

  function stubFetch(response: Partial<Response> & { json?: () => Promise<unknown> }) {
    const spy = vi.fn().mockResolvedValue({ ok: true, status: 200, ...response });
    vi.stubGlobal('fetch', spy);
    return spy;
  }

  it('returns the data array from a successful response', async () => {
    const mockData = [{ event_id: 'evt-1', source_system: 'odoo' }];
    stubFetch({ json: () => Promise.resolve({ data: mockData }) });

    await expect(fetchEvents(10)).resolves.toEqual(mockData);
  });

  it('sends no organization_id and attaches the bearer token', async () => {
    setAccessToken('test-access-token');
    const spy = stubFetch({ json: () => Promise.resolve({ data: [] }) });

    await fetchEvents(10);

    const [url, init] = spy.mock.calls[0] as [string, RequestInit];
    expect(url).not.toContain('organization_id');
    expect((init.headers as Record<string, string>).Authorization).toBe('Bearer test-access-token');
  });

  it('throws on a non-ok status', async () => {
    stubFetch({ ok: false, status: 500 });
    await expect(fetchEvents(10)).rejects.toThrow('500');
  });

  it('returns an empty array when the envelope carries no data', async () => {
    stubFetch({ json: () => Promise.resolve({}) });
    await expect(fetchEvents(10)).resolves.toEqual([]);
  });
});

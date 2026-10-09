import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import {
  approveEntityProposal,
  buildEntityListPath,
  buildProposalListPath,
  EntityApiError,
  getEntity,
  listEntities,
  listEntityProposals,
  rejectEntityProposal,
} from '@/services/entitiesApi';
import { clearAccessToken, setAccessToken } from '@/auth/accessTokenStore';
import { resetRefreshCoordinatorForTests } from '@/auth/apiClient';

/**
 * S13-7 — the entity API client: exactly the five S13-6 routes, the opaque cursor passed back verbatim, bodiless
 * decisions, and failures that carry only a status and the stable error code.
 */

function reply(status: number, json: unknown) {
  return Promise.resolve(new Response(JSON.stringify(json), { status, headers: { 'content-type': 'application/json' } }));
}

let fetchMock: ReturnType<typeof vi.fn>;

beforeEach(() => {
  resetRefreshCoordinatorForTests();
  setAccessToken('test-token');
  fetchMock = vi.fn();
  vi.stubGlobal('fetch', fetchMock);
});

afterEach(() => {
  vi.unstubAllGlobals();
  clearAccessToken();
});

function lastCall() {
  const [url, init] = fetchMock.mock.calls.at(-1)! as [string, RequestInit];
  return { url: new URL(url), init };
}

describe('entity list path', () => {
  it('sends only the frozen filters, the page size and the cursor', () => {
    const url = new URL(buildEntityListPath({ type: 'party', status: 'merged', q: '  north  ' }, 'opaque+/=='), 'http://x');
    expect(url.pathname).toBe('/v1/entities');
    expect([...url.searchParams.keys()].sort()).toEqual(['cursor', 'limit', 'q', 'status', 'type']);
    expect(url.searchParams.get('q')).toBe('north');
    expect(url.searchParams.get('limit')).toBe('50');
    // Verbatim: the cursor is never decoded, re-encoded by hand or altered.
    expect(url.searchParams.get('cursor')).toBe('opaque+/==');
  });

  it('omits empty filters and never sends an organization id', () => {
    const path = buildEntityListPath({ q: '   ' });
    expect(path).toBe('/v1/entities?limit=50');
    expect(path).not.toMatch(/organization/i);
  });

  it('proposal list defaults nothing silently: the status is explicit', () => {
    expect(buildProposalListPath('pending')).toBe('/v1/entities/proposals?status=pending&limit=50');
    expect(buildProposalListPath('superseded', 'c1')).toBe('/v1/entities/proposals?status=superseded&limit=50&cursor=c1');
  });
});

describe('reads', () => {
  it('listEntities unwraps items and next_cursor and invents no total', async () => {
    fetchMock.mockReturnValue(reply(200, {
      data: { items: [{ id: 'ent_a', name: 'A' }], next_cursor: 'next-opaque' },
      pagination: { total: null, limit: 50, cursor: 'next-opaque', has_more: true },
    }));
    const page = await listEntities({ status: 'active' });
    expect(page).toEqual({ items: [{ id: 'ent_a', name: 'A' }], nextCursor: 'next-opaque' });
    expect(Object.keys(page)).toEqual(['items', 'nextCursor']);
    expect(lastCall().init.headers).toMatchObject({ Authorization: 'Bearer test-token' });
  });

  it('getEntity calls the detail route with the encoded id', async () => {
    fetchMock.mockReturnValue(reply(200, { data: { id: 'ent_x' } }));
    await getEntity('ent_00000000-0000-4000-8000-000000000001');
    expect(lastCall().url.pathname).toBe('/v1/entities/ent_00000000-0000-4000-8000-000000000001');
    expect(lastCall().init.method ?? 'GET').toBe('GET');
  });

  it('listEntityProposals calls the literal proposals segment', async () => {
    fetchMock.mockReturnValue(reply(200, { data: { items: [], next_cursor: null } }));
    expect(await listEntityProposals('approved')).toEqual({ items: [], nextCursor: null });
    expect(lastCall().url.pathname).toBe('/v1/entities/proposals');
    expect(lastCall().url.searchParams.get('status')).toBe('approved');
  });

  it('a failure carries the status and the stable code, never the server message', async () => {
    fetchMock.mockReturnValue(reply(404, { data: null, errors: [{ code: 'ENTITY_NOT_FOUND', message: 'SENTINEL server detail' }] }));
    const err = await getEntity('ent_00000000-0000-4000-8000-000000000009').catch(e => e);
    expect(err).toBeInstanceOf(EntityApiError);
    expect(err.status).toBe(404);
    expect(err.code).toBe('ENTITY_NOT_FOUND');
    expect(err.message).not.toContain('SENTINEL');
  });

  it('a non-JSON failure still fails with the status', async () => {
    fetchMock.mockReturnValue(Promise.resolve(new Response('<html>bad gateway</html>', { status: 502 })));
    const err = await listEntities({}).catch(e => e);
    expect(err).toBeInstanceOf(EntityApiError);
    expect(err.status).toBe(502);
    expect(err.code).toBeNull();
  });
});

describe('decisions', () => {
  it.each([
    ['approve', approveEntityProposal],
    ['reject', rejectEntityProposal],
  ] as const)('%s is one bodiless POST to its route', async (verb, fn) => {
    fetchMock.mockReturnValue(reply(200, { data: { proposal_id: 'p', status: `${verb}d` } }));
    await fn('9e9e9e9e-0000-4000-8000-000000000001');
    expect(fetchMock).toHaveBeenCalledTimes(1);
    const { url, init } = lastCall();
    expect(url.pathname).toBe(`/v1/entities/proposals/9e9e9e9e-0000-4000-8000-000000000001/${verb}`);
    expect(init.method).toBe('POST');
    expect(init.body).toBeUndefined();
    expect(Object.keys(init.headers as object)).not.toContain('Content-Type');
  });

  it('409 is an EntityApiError with ENTITY_MERGE_CONFLICT, never a success', async () => {
    fetchMock.mockReturnValue(reply(409, { data: null, errors: [{ code: 'ENTITY_MERGE_CONFLICT', message: 'x' }] }));
    const err = await approveEntityProposal('9e9e9e9e-0000-4000-8000-000000000001').catch(e => e);
    expect(err).toBeInstanceOf(EntityApiError);
    expect(err.status).toBe(409);
    expect(err.code).toBe('ENTITY_MERGE_CONFLICT');
  });

  it('a network failure propagates (it is never read as success)', async () => {
    fetchMock.mockRejectedValue(new TypeError('Failed to fetch'));
    await expect(rejectEntityProposal('9e9e9e9e-0000-4000-8000-000000000001')).rejects.toBeInstanceOf(TypeError);
  });
});

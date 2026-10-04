import { describe, it, expect, vi, afterEach, beforeEach } from 'vitest';
import {
  ConnectorRegistrationOutcomeUnknownError, ConnectorRegistrationRejectedError, registerConnector,
} from '@/services/connectorRegistrationApi';
import { clearAccessToken, setAccessToken } from '@/auth/accessTokenStore';
import { resetRefreshCoordinatorForTests } from '@/auth/apiClient';
import { refresh } from '@/auth/authApi';
import type { RegisterConnectorRequest } from '@/types/connectorRegistration';

/**
 * AF-2 — the registration client: exactly one authenticated `POST /v1/connectors`, never retried by this module, and
 * three distinguishable outcomes — created, refused (4xx: nothing was created) and UNKNOWN (no usable answer).
 */

vi.mock('@/auth/authApi', async () => {
  const actual = await vi.importActual<typeof import('@/auth/authApi')>('@/auth/authApi');
  return { ...actual, refresh: vi.fn() };
});

const REQUEST: RegisterConnectorRequest = {
  connector_type: 'industrial', source_system: 'zeta_system', auth_method: 'basic', transport_mode: 'webhook',
  event_type_definitions: [{ event_type: 'zz', default_category: 'c', default_subcategory: 's', default_severity: 'info', default_ai_tags: [] }],
  ues_mapping: {}, retry_policy: { max_retries: 7, backoff_strategy: 'linear', dlq_topic: 'q' },
  rate_limit_policy: { max_requests_per_minute: 13, burst_ceiling: 2 }, version: 'zz', backfill_supported: false,
  incremental_sync_supported: false,
};

function respond(status: number, body?: unknown) {
  return { ok: status >= 200 && status < 300, status, json: () => (body === undefined ? Promise.reject(new SyntaxError('no body')) : Promise.resolve(body)) };
}

describe('connectorRegistrationApi', () => {
  beforeEach(() => { resetRefreshCoordinatorForTests(); clearAccessToken(); vi.mocked(refresh).mockReset(); });
  afterEach(() => { vi.unstubAllGlobals(); clearAccessToken(); });

  it('POSTs the request once, as JSON, with the bearer token and no organization, and returns the created connector', async () => {
    setAccessToken('test-access-token');
    const spy = vi.fn().mockResolvedValue(respond(201, { data: { connector_id: 'new-id', source_system: 'zeta_system' } }));
    vi.stubGlobal('fetch', spy);

    const created = await registerConnector(REQUEST);

    expect(created.connector_id).toBe('new-id');
    expect(spy).toHaveBeenCalledTimes(1);
    const [url, init] = spy.mock.calls[0] as [string, RequestInit];
    expect(url.endsWith('/v1/connectors')).toBe(true);
    expect(url).not.toMatch(/organization|\?/);
    expect(init.method).toBe('POST');
    const headers = init.headers as Record<string, string>;
    expect(headers['Content-Type']).toBe('application/json');
    expect(headers.Authorization).toBe('Bearer test-access-token');
    expect(JSON.parse(init.body as string)).toEqual(REQUEST);
  });

  it('a network failure is an UNKNOWN outcome and is never retried', async () => {
    const spy = vi.fn().mockRejectedValue(new TypeError('Failed to fetch'));
    vi.stubGlobal('fetch', spy);
    await expect(registerConnector(REQUEST)).rejects.toBeInstanceOf(ConnectorRegistrationOutcomeUnknownError);
    expect(spy).toHaveBeenCalledTimes(1);
  });

  it.each([500, 502, 503, 504, 408])('HTTP %i is an UNKNOWN outcome (the request may have been handled), not retried', async status => {
    const spy = vi.fn().mockResolvedValue(respond(status, { errors: [{ code: 'INTERNAL_ERROR', message: 'x' }] }));
    vi.stubGlobal('fetch', spy);
    await expect(registerConnector(REQUEST)).rejects.toBeInstanceOf(ConnectorRegistrationOutcomeUnknownError);
    expect(spy).toHaveBeenCalledTimes(1);
  });

  it('a 201 whose body names no connector is UNKNOWN — the dashboard never guesses which connector was created', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(respond(201, { data: { source_system: 'zeta_system' } })));
    await expect(registerConnector(REQUEST)).rejects.toBeInstanceOf(ConnectorRegistrationOutcomeUnknownError);
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(respond(201)));
    await expect(registerConnector(REQUEST)).rejects.toBeInstanceOf(ConnectorRegistrationOutcomeUnknownError);
  });

  it.each([400, 403, 409, 422])('HTTP %i is a refusal carrying the server errors', async status => {
    const errors = [{ code: 'VALIDATION_ERROR', message: 'event_type_definitions must contain at least one event type', field: null }];
    const spy = vi.fn().mockResolvedValue(respond(status, { errors }));
    vi.stubGlobal('fetch', spy);
    const err = await registerConnector(REQUEST).catch(e => e);
    expect(err).toBeInstanceOf(ConnectorRegistrationRejectedError);
    expect(err).toMatchObject({ status, errors });
    expect(spy).toHaveBeenCalledTimes(1);
  });

  it('a refusal with an unreadable body still reports the status, with no errors', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(respond(422)));
    await expect(registerConnector(REQUEST)).rejects.toMatchObject({ status: 422, errors: [] });
  });

  it('401 with a failed refresh is a refusal; the POST was sent once', async () => {
    vi.mocked(refresh).mockRejectedValue(new Error('no session'));
    const spy = vi.fn().mockResolvedValue(respond(401));
    vi.stubGlobal('fetch', spy);
    await expect(registerConnector(REQUEST)).rejects.toMatchObject({ status: 401 });
    expect(spy).toHaveBeenCalledTimes(1);
  });

  it('the shared transport re-sends only after a 401 — which the server answered before the handler ran', async () => {
    vi.mocked(refresh).mockResolvedValue({ accessToken: 'fresh' } as never);
    const spy = vi.fn()
      .mockResolvedValueOnce(respond(401))
      .mockResolvedValueOnce(respond(201, { data: { connector_id: 'new-id' } }));
    vi.stubGlobal('fetch', spy);
    await expect(registerConnector(REQUEST)).resolves.toMatchObject({ connector_id: 'new-id' });
    expect(spy).toHaveBeenCalledTimes(2);
  });
});

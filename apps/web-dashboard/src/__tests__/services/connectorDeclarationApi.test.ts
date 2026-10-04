import { describe, it, expect, vi, afterEach, beforeEach } from 'vitest';
import {
  DeclarationUpdateOutcomeUnknownError, DeclarationUpdateRejectedError,
  readConnectorEventTypeDefinitions, replaceConnectorEventTypeDefinitions,
} from '@/services/connectorDeclarationApi';
import { clearAccessToken, setAccessToken } from '@/auth/accessTokenStore';
import { ApiError, resetRefreshCoordinatorForTests } from '@/auth/apiClient';
import type { ConnectorTypeEventDefinition } from '@/types/connectorType';

/** AF-3 — the declaration client: GET the current set, PUT only `event_type_definitions`, once, never retried. */

const DEF: ConnectorTypeEventDefinition = {
  event_type: 'zz_alarm_raised', default_category: 'operations', default_subcategory: 'alarm', default_severity: 'info', default_ai_tags: [],
};

function respond(status: number, body?: unknown) {
  return { ok: status >= 200 && status < 300, status, json: () => (body === undefined ? Promise.reject(new SyntaxError('none')) : Promise.resolve(body)) };
}

describe('connectorDeclarationApi', () => {
  beforeEach(() => { resetRefreshCoordinatorForTests(); clearAccessToken(); setAccessToken('t'); });
  afterEach(() => { vi.unstubAllGlobals(); clearAccessToken(); });

  it('reads the current event_type_definitions from GET /v1/connectors/{id}', async () => {
    const spy = vi.fn().mockResolvedValue(respond(200, { data: { connector_id: 'c-1', event_type_definitions: [DEF] } }));
    vi.stubGlobal('fetch', spy);
    await expect(readConnectorEventTypeDefinitions('c-1')).resolves.toEqual([DEF]);
    const [url, init] = spy.mock.calls[0] as [string, RequestInit];
    expect(url.endsWith('/v1/connectors/c-1')).toBe(true);
    expect(init.method ?? 'GET').toBe('GET');
  });

  it('a read error or a missing declaration surfaces as ApiError', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(respond(404)));
    await expect(readConnectorEventTypeDefinitions('c-1')).rejects.toMatchObject({ status: 404 });
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(respond(200, { data: {} })));
    await expect(readConnectorEventTypeDefinitions('c-1')).rejects.toBeInstanceOf(ApiError);
  });

  it('PUTs exactly { event_type_definitions } once — no other field, no fence, no organization', async () => {
    const spy = vi.fn().mockResolvedValue(respond(200, { data: {} }));
    vi.stubGlobal('fetch', spy);
    await replaceConnectorEventTypeDefinitions('c-1', [DEF]);
    expect(spy).toHaveBeenCalledTimes(1);
    const [url, init] = spy.mock.calls[0] as [string, RequestInit];
    expect(url.endsWith('/v1/connectors/c-1')).toBe(true);
    expect(url).not.toMatch(/organization|\?/);
    expect(init.method).toBe('PUT');
    expect(JSON.parse(init.body as string)).toEqual({ event_type_definitions: [DEF] });
  });

  it('network failure and 5xx / 408 are UNKNOWN and not retried', async () => {
    for (const make of [() => vi.fn().mockRejectedValue(new TypeError('x')), () => vi.fn().mockResolvedValue(respond(503)), () => vi.fn().mockResolvedValue(respond(408))]) {
      const spy = make();
      vi.stubGlobal('fetch', spy);
      await expect(replaceConnectorEventTypeDefinitions('c-1', [DEF])).rejects.toBeInstanceOf(DeclarationUpdateOutcomeUnknownError);
      expect(spy).toHaveBeenCalledTimes(1);
    }
  });

  it.each([400, 403, 404, 409, 422])('HTTP %i is a refusal with the server errors', async status => {
    const errors = [{ code: 'VALIDATION_ERROR', message: 'm' }];
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(respond(status, { errors })));
    const err = await replaceConnectorEventTypeDefinitions('c-1', [DEF]).catch(e => e);
    expect(err).toBeInstanceOf(DeclarationUpdateRejectedError);
    expect(err).toMatchObject({ status, errors });
  });
});

import { describe, it, expect, vi, afterEach } from 'vitest';
import {
  fetchConfiguration, fetchConfigurationSchema, saveConfiguration,
  ConfigurationConflictError, ConfigurationOwnershipError, ConfigurationValidationError,
} from '@/services/connectorConfigurationApi';

/**
 * THE GENERIC CONFIGURATION CLIENT.
 *
 * What matters here is the CONCURRENCY CONTRACT and the shape of what is sent — a client that
 * reconstructs an ETag, retries a stale write, or leaks a secret into a URL would each be a real
 * defect that no amount of component testing would surface.
 */
vi.mock('@/auth/accessTokenStore', () => ({
  getAccessToken: () => 'token', setAccessToken: vi.fn(), clearAccessToken: vi.fn(),
}));

const CONNECTOR = 'c1000000-0000-4000-8000-000000000001';

function stubFetch(response: Partial<Response> & { headers?: Headers }) {
  const spy = vi.fn().mockResolvedValue({
    ok: true, status: 200,
    headers: response.headers ?? new Headers(),
    json: () => Promise.resolve({ data: {} }),
    ...response,
  });
  vi.stubGlobal('fetch', spy);
  return spy;
}

afterEach(() => { vi.unstubAllGlobals(); vi.restoreAllMocks(); });

describe('reads', () => {
  it('addresses configuration by CONNECTOR ID, never by source system', async () => {
    const spy = stubFetch({ json: () => Promise.resolve({ data: { fields: [] } }) });

    await fetchConfigurationSchema(CONNECTOR);
    await fetchConfiguration(CONNECTOR);

    const urls = spy.mock.calls.map(c => c[0] as string);
    expect(urls[0]).toContain(`/v1/connectors/${CONNECTOR}/configuration/schema`);
    expect(urls[1]).toContain(`/v1/connectors/${CONNECTOR}/configuration`);

    // The retired routes must never be reached from here.
    for (const url of urls) {
      expect(url).not.toContain('/v1/connectors/odoo/configure');
      expect(url).not.toContain('/v1/connectors/odoo/config');
    }
  });

  it('returns the ETag exactly as the server sent it', async () => {
    stubFetch({
      headers: new Headers({ ETag: '"cfg-1:7"' }),
      json: () => Promise.resolve({ data: { configuration_revision: 7 } }),
    });

    const result = await fetchConfiguration(CONNECTOR);

    // VERBATIM. A reconstructed tag would be the client asserting a revision it never read.
    expect(result.etag).toBe('"cfg-1:7"');
  });
});

describe('writes', () => {
  it('sends the ETag back as a strong If-Match', async () => {
    const spy = stubFetch({ json: () => Promise.resolve({ data: {} }) });

    await saveConfiguration(CONNECTOR, '"cfg-1:7"', { schema_version: 1, values: {} });

    const init = spy.mock.calls[0][1] as RequestInit;
    expect(init.method).toBe('PUT');
    expect((init.headers as Record<string, string>)['If-Match']).toBe('"cfg-1:7"');
  });

  it('omits the secrets array entirely when everything is retained', async () => {
    const spy = stubFetch({ json: () => Promise.resolve({ data: {} }) });

    await saveConfiguration(CONNECTOR, '"cfg-1:1"', { schema_version: 1, values: { url: 'x' } });

    const body = JSON.parse((spy.mock.calls[0][1] as RequestInit).body as string);
    expect(body).not.toHaveProperty('secrets');
  });

  it('sends a value ONLY for set, never for clear', async () => {
    const spy = stubFetch({ json: () => Promise.resolve({ data: {} }) });

    await saveConfiguration(CONNECTOR, '"cfg-1:1"', {
      schema_version: 1,
      values: {},
      secrets: [
        { key: 'api_key', action: 'set', value: 'new-value' },
        { key: 'optional', action: 'clear' },
      ],
    });

    const body = JSON.parse((spy.mock.calls[0][1] as RequestInit).body as string);
    expect(body.secrets[0]).toEqual({ key: 'api_key', action: 'set', value: 'new-value' });
    expect(body.secrets[1]).toEqual({ key: 'optional', action: 'clear' });
    expect(body.secrets[1]).not.toHaveProperty('value');
  });

  it('never places a secret in the URL', async () => {
    const spy = stubFetch({ json: () => Promise.resolve({ data: {} }) });

    await saveConfiguration(CONNECTOR, '"cfg-1:1"', {
      schema_version: 1, values: {},
      secrets: [{ key: 'api_key', action: 'set', value: 'super-secret-value' }],
    });

    expect(spy.mock.calls[0][0] as string).not.toContain('super-secret-value');
  });

  /** 412 and 428 both mean "you are not writing what you read". Neither may be retried blindly. */
  it.each([[412], [428]])('surfaces a %d precondition as a conflict, not a retry', async status => {
    stubFetch({ ok: false, status, json: () => Promise.resolve({ errors: [] }) });

    await expect(
      saveConfiguration(CONNECTOR, '"cfg-1:1"', { schema_version: 1, values: {} }),
    ).rejects.toBeInstanceOf(ConfigurationConflictError);
  });

  it('surfaces 422 as field-level validation the form can render', async () => {
    stubFetch({
      ok: false, status: 422,
      json: () => Promise.resolve({
        errors: [{ code: 'CONFIGURATION_VALIDATION_ERROR', message: 'Provide the base URL.', field: 'url' }],
      }),
    });

    const error = await saveConfiguration(CONNECTOR, '"cfg-1:1"', { schema_version: 1, values: {} })
      .catch(e => e);

    expect(error).toBeInstanceOf(ConfigurationValidationError);
    expect((error as ConfigurationValidationError).errors[0].field).toBe('url');
  });

  it('surfaces an ownership refusal with its stable code', async () => {
    stubFetch({
      ok: false, status: 409,
      json: () => Promise.resolve({
        errors: [{ code: 'ODOO_ADOPTION_VERIFICATION_REQUIRED', message: 'Frozen until verified.' }],
      }),
    });

    const error = await saveConfiguration(CONNECTOR, '"cfg-1:1"', { schema_version: 1, values: {} })
      .catch(e => e);

    expect(error).toBeInstanceOf(ConfigurationOwnershipError);
    expect((error as ConfigurationOwnershipError).code).toBe('ODOO_ADOPTION_VERIFICATION_REQUIRED');
  });

  it('exposes no adopt or activate helper at all', async () => {
    const api = await import('@/services/connectorConfigurationApi');
    const names = Object.keys(api).join(' ').toLowerCase();

    // Those endpoints exist and are Manage-gated, but they are controlled operator actions for the
    // cutover. The ordinary dashboard must have no path to them.
    expect(names).not.toContain('adopt');
    expect(names).not.toContain('activate');
  });
});

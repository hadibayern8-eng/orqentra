import * as fs from 'fs';
import * as path from 'path';
import { IngestClient } from '../src/ingest-client';
import type { OdooRawEvent } from '../src/mapper';
import type { FetchFn, HttpResponse } from '../src/ingest-client';

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

const OPTIONS = {
  ingestUrl: 'http://ingest.test.local',
  apiKey: 'test-bearer-token',
};

function makeEvent(overrides: Partial<OdooRawEvent> = {}): OdooRawEvent {
  return {
    source_system: 'odoo',
    source_record_id: '1042',
    source_record_model: 'sale.order',
    source_event_type: 'order_created',
    connector_id: 'conn-test-001',
    organization_id: 'org-test-abc',
    event_time: '2026-06-01T09:15:00.000Z',
    source_raw: 'SO/2026/01042',
    source_category: 'business_system',
    department: 'Enterprise Sales',
    location: 'Main Warehouse',
    category: 'financial',
    subcategory: 'order_created',
    preliminary_severity: 'info',
    entities: [
      { type: 'customer', canonical_id: 'odoo:partner:87', name: 'Acme Ltd', role: 'causal' },
    ],
    payload: { order_name: 'SO/2026/01042', amount_total: 45600 },
    ...overrides,
  };
}

// Returns jest.Mock so tests can inspect .mock.calls; pass as FetchFn to IngestClient.
function okFetch(responseBody: Record<string, unknown> = {}) {
  return jest.fn<Promise<HttpResponse>, Parameters<FetchFn>>().mockResolvedValue({
    ok: true,
    status: 202,
    json: async () => responseBody,
  } satisfies HttpResponse);
}

function parseSentBody(mockFetch: jest.Mock): Record<string, unknown> {
  const [, init] = mockFetch.mock.calls[0] as [string, { body: string }];
  return JSON.parse(init.body) as Record<string, unknown>;
}

// ---------------------------------------------------------------------------
// URL and method
// ---------------------------------------------------------------------------

describe('IngestClient — request target', () => {
  it('POSTs to {ingestUrl}/v1/events', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent());

    expect(mockFetch).toHaveBeenCalledWith(
      'http://ingest.test.local/v1/events',
      expect.objectContaining({ method: 'POST' }),
    );
  });
});

// ---------------------------------------------------------------------------
// Authorization header
// ---------------------------------------------------------------------------

describe('IngestClient — authorization', () => {
  it('sends Authorization: Bearer <apiKey>', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent());

    const [, init] = mockFetch.mock.calls[0] as [string, { headers: Record<string, string> }];
    expect(init.headers['Authorization']).toBe(`Bearer ${OPTIONS.apiKey}`);
  });

  it('sends Content-Type: application/json', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent());

    const [, init] = mockFetch.mock.calls[0] as [string, { headers: Record<string, string> }];
    expect(init.headers['Content-Type']).toBe('application/json');
  });
});

// ---------------------------------------------------------------------------
// source_category translation
// ---------------------------------------------------------------------------

describe('IngestClient — source_category mapping', () => {
  it('translates business_system → erp', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent({ source_category: 'business_system' }));

    const body = parseSentBody(mockFetch as jest.Mock);
    expect(body['source_category']).toBe('erp');
  });

  it('always sends erp regardless of input source_category', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent());

    const body = parseSentBody(mockFetch as jest.Mock);
    expect(body['source_category']).toBe('erp');
  });
});

// ---------------------------------------------------------------------------
// source_raw fallback
// ---------------------------------------------------------------------------

describe('IngestClient — source_raw', () => {
  it('uses source_raw when non-null', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent({ source_raw: 'SO/2026/01042' }));

    const body = parseSentBody(mockFetch as jest.Mock);
    expect(body['source_raw']).toBe('SO/2026/01042');
  });

  it('falls back to source_event_type when source_raw is null', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent({ source_raw: null }));

    const body = parseSentBody(mockFetch as jest.Mock);
    expect(body['source_raw']).toBe('order_created');
  });
});

// ---------------------------------------------------------------------------
// Required IngestEventDto fields
// ---------------------------------------------------------------------------

describe('IngestClient — required payload fields', () => {
  it('includes organization_id', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent());
    expect(parseSentBody(mockFetch as jest.Mock)['organization_id']).toBe('org-test-abc');
  });

  it('includes connector_id', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent());
    expect(parseSentBody(mockFetch as jest.Mock)['connector_id']).toBe('conn-test-001');
  });

  it('includes event_time', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent());
    expect(parseSentBody(mockFetch as jest.Mock)['event_time']).toBe('2026-06-01T09:15:00.000Z');
  });

  it('includes source_system = odoo', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent());
    expect(parseSentBody(mockFetch as jest.Mock)['source_system']).toBe('odoo');
  });

  it('includes payload object', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent());
    expect(typeof parseSentBody(mockFetch as jest.Mock)['payload']).toBe('object');
  });
});

// ---------------------------------------------------------------------------
// Connector metadata embedded in payload
// ---------------------------------------------------------------------------

describe('IngestClient — connector metadata in payload', () => {
  it('embeds _source_event_type in payload', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent());
    const payload = parseSentBody(mockFetch as jest.Mock)['payload'] as Record<string, unknown>;
    expect(payload['_source_event_type']).toBe('order_created');
  });

  it('embeds _source_record_id in payload', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent());
    const payload = parseSentBody(mockFetch as jest.Mock)['payload'] as Record<string, unknown>;
    expect(payload['_source_record_id']).toBe('1042');
  });

  it('embeds _source_record_model in payload', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent());
    const payload = parseSentBody(mockFetch as jest.Mock)['payload'] as Record<string, unknown>;
    expect(payload['_source_record_model']).toBe('sale.order');
  });

  it('embeds _category in payload', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent());
    const payload = parseSentBody(mockFetch as jest.Mock)['payload'] as Record<string, unknown>;
    expect(payload['_category']).toBe('financial');
  });

  it('embeds _preliminary_severity in payload', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent());
    const payload = parseSentBody(mockFetch as jest.Mock)['payload'] as Record<string, unknown>;
    expect(payload['_preliminary_severity']).toBe('info');
  });

  it('embeds _entities array in payload', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent());
    const payload = parseSentBody(mockFetch as jest.Mock)['payload'] as Record<string, unknown>;
    expect(Array.isArray(payload['_entities'])).toBe(true);
  });

  it('preserves original event payload fields', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent());
    const payload = parseSentBody(mockFetch as jest.Mock)['payload'] as Record<string, unknown>;
    expect(payload['amount_total']).toBe(45600);
    expect(payload['order_name']).toBe('SO/2026/01042');
  });
});

// ---------------------------------------------------------------------------
// Optional fields — department and location
// ---------------------------------------------------------------------------

describe('IngestClient — optional fields', () => {
  it('includes department when non-null', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent({ department: 'Finance' }));
    expect(parseSentBody(mockFetch as jest.Mock)['department']).toBe('Finance');
  });

  it('omits department when null', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent({ department: null }));
    expect(parseSentBody(mockFetch as jest.Mock)).not.toHaveProperty('department');
  });

  it('includes location when non-null', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent({ location: 'Warehouse A' }));
    expect(parseSentBody(mockFetch as jest.Mock)['location']).toBe('Warehouse A');
  });

  it('omits location when null', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent({ location: null }));
    expect(parseSentBody(mockFetch as jest.Mock)).not.toHaveProperty('location');
  });
});

// ---------------------------------------------------------------------------
// Credential safety
// ---------------------------------------------------------------------------

describe('IngestClient — credential safety', () => {
  it('does not include apiKey in the request body', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent());

    const [, init] = mockFetch.mock.calls[0] as [string, { body: string }];
    expect(init.body).not.toContain(OPTIONS.apiKey);
  });

  it('apiKey is only in Authorization header, not elsewhere', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    await new IngestClient(OPTIONS, mockFetch).send(makeEvent());

    const [url, init] = mockFetch.mock.calls[0] as [
      string,
      { headers: Record<string, string>; body: string },
    ];
    expect(init.headers['Authorization']).toBe(`Bearer ${OPTIONS.apiKey}`);
    expect(url).not.toContain(OPTIONS.apiKey);
    expect(init.body).not.toContain(OPTIONS.apiKey);
  });
});

// ---------------------------------------------------------------------------
// Error handling
// ---------------------------------------------------------------------------

describe('IngestClient — error handling', () => {
  it('throws when ingest returns HTTP 422', async () => {
    const mockFetch = jest.fn<Promise<HttpResponse>, Parameters<FetchFn>>().mockResolvedValue({
      ok: false,
      status: 422,
      json: async () => ({ errors: [] }),
    } satisfies HttpResponse);

    await expect(new IngestClient(OPTIONS, mockFetch).send(makeEvent())).rejects.toThrow(
      'HTTP 422',
    );
  });

  it('throws when ingest returns HTTP 503', async () => {
    const mockFetch = jest.fn<Promise<HttpResponse>, Parameters<FetchFn>>().mockResolvedValue({
      ok: false,
      status: 503,
      json: async () => ({}),
    } satisfies HttpResponse);

    await expect(new IngestClient(OPTIONS, mockFetch).send(makeEvent())).rejects.toThrow(
      'HTTP 503',
    );
  });

  it('error message includes source_event_type for traceability', async () => {
    const mockFetch = jest.fn<Promise<HttpResponse>, Parameters<FetchFn>>().mockResolvedValue({
      ok: false,
      status: 400,
      json: async () => ({}),
    } satisfies HttpResponse);

    await expect(
      new IngestClient(OPTIONS, mockFetch).send(makeEvent({ source_event_type: 'supplier_delay' })),
    ).rejects.toThrow('supplier_delay');
  });
});

// ---------------------------------------------------------------------------
// Return value
// ---------------------------------------------------------------------------

describe('IngestClient — response', () => {
  it('returns event_id from ingest response', async () => {
    const mockFetch = okFetch({ event_id: 'evt-abc-123', source_idempotency_key: 'sha256hash' });
    const result = await new IngestClient(OPTIONS, mockFetch).send(makeEvent());
    expect(result.event_id).toBe('evt-abc-123');
  });

  it('returns source_idempotency_key from ingest response', async () => {
    const mockFetch = okFetch({ event_id: 'evt-abc-123', source_idempotency_key: 'sha256hash' });
    const result = await new IngestClient(OPTIONS, mockFetch).send(makeEvent());
    expect(result.source_idempotency_key).toBe('sha256hash');
  });
});

// ---------------------------------------------------------------------------
// sendBatch
// ---------------------------------------------------------------------------

describe('IngestClient — sendBatch', () => {
  it('returns a settled result per event', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    const results = await new IngestClient(OPTIONS, mockFetch).sendBatch([
      makeEvent(),
      makeEvent({ source_event_type: 'inventory_threshold' }),
      makeEvent({ source_event_type: 'supplier_delay' }),
    ]);
    expect(results).toHaveLength(3);
    expect(mockFetch).toHaveBeenCalledTimes(3);
  });

  it('returns fulfilled for successful sends', async () => {
    const mockFetch = okFetch({ event_id: 'e1', source_idempotency_key: 'k1' });
    const results = await new IngestClient(OPTIONS, mockFetch).sendBatch([makeEvent()]);
    expect(results[0].status).toBe('fulfilled');
  });

  it('returns rejected for failed sends without throwing', async () => {
    let callCount = 0;
    const mockFetch = jest.fn<Promise<HttpResponse>, Parameters<FetchFn>>().mockImplementation(() => {
      callCount++;
      if (callCount === 2) {
        return Promise.resolve({ ok: false, status: 503, json: async () => ({}) } satisfies HttpResponse);
      }
      return Promise.resolve({
        ok: true,
        status: 202,
        json: async () => ({ event_id: `e${callCount}`, source_idempotency_key: 'k' }),
      } satisfies HttpResponse);
    });

    const results = await new IngestClient(OPTIONS, mockFetch).sendBatch([
      makeEvent(),
      makeEvent(),
      makeEvent(),
    ]);

    expect(results[0].status).toBe('fulfilled');
    expect(results[1].status).toBe('rejected');
    expect(results[2].status).toBe('fulfilled');
  });

  it('returns empty array for empty input', async () => {
    const mockFetch = okFetch({});
    const results = await new IngestClient(OPTIONS, mockFetch).sendBatch([]);
    expect(results).toHaveLength(0);
    expect(mockFetch).not.toHaveBeenCalled();
  });
});

// ---------------------------------------------------------------------------
// No Kafka dependency
// ---------------------------------------------------------------------------

describe('IngestClient — no Kafka dependency', () => {
  it('ingest-client.ts does not import kafka', () => {
    const src = fs.readFileSync(
      path.join(__dirname, '../src/ingest-client.ts'),
      'utf8',
    );
    expect(src).not.toMatch(/from ['"]kafkajs['"]/);
    expect(src).not.toMatch(/require\(['"]kafkajs['"]\)/);
  });

  it('polling.ts does not import kafkajs directly', () => {
    const src = fs.readFileSync(
      path.join(__dirname, '../src/polling.ts'),
      'utf8',
    );
    expect(src).not.toMatch(/from ['"]kafkajs['"]/);
  });

  it('package.json has no kafka dependency', () => {
    const pkg = JSON.parse(
      fs.readFileSync(path.join(__dirname, '../package.json'), 'utf8'),
    ) as Record<string, unknown>;
    const deps = {
      ...(pkg['dependencies'] as Record<string, string> | undefined ?? {}),
      ...(pkg['devDependencies'] as Record<string, string> | undefined ?? {}),
    };
    const kafkaKeys = Object.keys(deps).filter((k) => k.toLowerCase().includes('kafka'));
    expect(kafkaKeys).toHaveLength(0);
  });
});

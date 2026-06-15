/**
 * HTTP client for submitting raw connector events to orqentra-ingest.
 *
 * Responsibilities of this layer:
 * - Translate OdooRawEvent fields into the shape IngestEventDto expects.
 * - Map source_category: 'business_system' → 'erp' (Odoo is always an ERP;
 *   IngestEventDto accepts 'erp' | 'collaboration' | 'security' | 'infrastructure' | 'industrial').
 * - Include connector identity fields (source_record_id, source_record_model,
 *   source_event_type, entities) inside payload so orqentra-ingest can use them
 *   for idempotency key generation and downstream enrichment.
 * - Send Authorization Bearer header; never log or serialize the API key.
 *
 * Rules:
 * - Never publish to Kafka directly.
 * - Never generate event_id — owned by orqentra-ingest.
 * - Never generate source_idempotency_key — owned by orqentra-ingest.
 */

import type { OdooRawEvent } from './mapper';

export interface HttpResponse {
  readonly ok: boolean;
  readonly status: number;
  json(): Promise<unknown>;
}

export type FetchFn = (
  url: string,
  init: { method: string; headers: Record<string, string>; body: string },
) => Promise<HttpResponse>;

export interface IngestClientOptions {
  ingestUrl: string;
  apiKey: string;
}

export interface IngestResult {
  event_id: string;
  source_idempotency_key: string;
}

const defaultFetch: FetchFn = (url, init) =>
  (globalThis as unknown as { fetch: FetchFn }).fetch(url, init);

export class IngestClient {
  constructor(
    private readonly options: IngestClientOptions,
    private readonly fetchFn: FetchFn = defaultFetch,
  ) {}

  async send(event: OdooRawEvent): Promise<IngestResult> {
    const body: Record<string, unknown> = {
      organization_id: event.organization_id,
      connector_id: event.connector_id,
      event_time: event.event_time,
      source_category: 'erp',
      source_system: event.source_system,
      source_raw: event.source_raw ?? event.source_event_type,
      payload: {
        ...event.payload,
        _source_event_type: event.source_event_type,
        _source_record_id: event.source_record_id,
        _source_record_model: event.source_record_model,
        _category: event.category,
        _subcategory: event.subcategory,
        _preliminary_severity: event.preliminary_severity,
        _entities: event.entities,
      },
    };

    if (event.department != null) body['department'] = event.department;
    if (event.location != null) body['location'] = event.location;

    const response = await this.fetchFn(`${this.options.ingestUrl}/v1/events`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        'Authorization': `Bearer ${this.options.apiKey}`,
      },
      body: JSON.stringify(body),
    });

    if (!response.ok) {
      throw new Error(
        `Ingest rejected event [${event.source_event_type}]: HTTP ${response.status}`,
      );
    }

    return response.json() as Promise<IngestResult>;
  }

  async sendBatch(events: OdooRawEvent[]): Promise<PromiseSettledResult<IngestResult>[]> {
    return Promise.allSettled(events.map((e) => this.send(e)));
  }
}

import type { MockApi, RecordedCall } from './harness';
import { SYNTHETIC_ORG_ID } from './harness';

/**
 * A STATEFUL, SYNTHETIC CONNECTOR BACKEND for AF-5 browser tests, mounted on the H1 MockApi.
 *
 * It emulates only the already-pinned frontend contracts — the same envelopes the Vitest suites mock — and only as much
 * behaviour as the workflow needs to be truthful: a registration creates a connector with the server-chosen id, the
 * configuration has a revision and an ETag that a PUT must match, a secret is write-only (only its `configured` flag is
 * ever readable), Test Connection is what flips `configuration_verified`, Discovery reports coverage, and a declaration
 * PUT replaces the stored definitions. Nothing here is a production rule; nothing here reaches a network.
 *
 * Every id and value is synthetic.
 */

export interface EventDefinition {
  event_type: string;
  default_category: string;
  default_subcategory: string;
  default_severity: string;
  default_ai_tags: string[];
}

export function definition(event_type: string, category = 'commercial', subcategory = 'harness'): EventDefinition {
  return { event_type, default_category: category, default_subcategory: subcategory, default_severity: 'info', default_ai_tags: [] };
}

export interface ConnectorTypeEntry {
  source_system: string;
  display_name: string;
  connector_type: string;
  capabilities: string[];
  auth_methods: string[];
  transport_modes: string[];
  default_polling_interval_sec: number | null;
  declarable_event_types: EventDefinition[];
  required_event_types: string[];
  initial_event_type_definitions: EventDefinition[];
  registration_defaults: {
    retry_policy: { max_retries: number; backoff_strategy: string; dlq_topic: string };
    rate_limit_policy: { max_requests_per_minute: number; burst_ceiling: number };
    ues_mapping: Record<string, unknown>;
    version: string;
    backfill_supported: boolean;
    incremental_sync_supported: boolean;
  };
}

const REQUIRED = definition('nw_order_upserted');
const INITIAL = definition('nw_invoice_posted', 'finance', 'invoice');
const OPTIONAL_CUSTOMER = definition('nw_customer_snapshot', 'master_data', 'partner');
const OPTIONAL_VENDOR = definition('nw_vendor_snapshot', 'master_data', 'vendor');

/** The main workflow type: one auth, one transport (both shown read-only), a polling default, required + initial + optional events. */
export function northwindType(): ConnectorTypeEntry {
  return {
    source_system: 'northwind_erp',
    // Deliberately long: the review and type list must wrap it at tablet width.
    display_name: 'Northwind Enterprise Resource Planning Cloud (Synthetic Browser Harness Edition)',
    connector_type: 'erp',
    capabilities: ['discovery', 'incremental_sync', 'sync', 'test_connection'],
    auth_methods: ['oauth2'],
    transport_modes: ['polling'],
    default_polling_interval_sec: 300,
    declarable_event_types: [REQUIRED, INITIAL, OPTIONAL_CUSTOMER, OPTIONAL_VENDOR],
    required_event_types: ['nw_order_upserted'],
    initial_event_type_definitions: [REQUIRED, INITIAL],
    registration_defaults: {
      retry_policy: { max_retries: 2, backoff_strategy: 'exponential', dlq_topic: 'harness.dlq.pipeline' },
      rate_limit_policy: { max_requests_per_minute: 30, burst_ceiling: 5 },
      ues_mapping: {},
      version: '9.9-harness',
      backfill_supported: false,
      incremental_sync_supported: true,
    },
  };
}

/** A second type with choices, so the review's auth / transport radios are exercised. Listed SECOND by the server. */
export function multiChoiceType(): ConnectorTypeEntry {
  return {
    ...northwindType(),
    source_system: 'harness_multi',
    display_name: 'Harness Multi-Choice Source',
    connector_type: 'industrial',
    auth_methods: ['api_key', 'basic'],
    transport_modes: ['polling', 'webhook'],
    declarable_event_types: [definition('hm_pulse_recorded', 'telemetry', 'pulse')],
    required_event_types: [],
    initial_event_type_definitions: [definition('hm_pulse_recorded', 'telemetry', 'pulse')],
  };
}

export const CONFIG_SCHEMA_FIELDS = [
  { key: 'base_url', label: 'Service URL', description: 'The tenant endpoint of the source.', type: 'Uri', required: true, secret: false, group: 'Connection', order: 1 },
  { key: 'company', label: 'Company', description: null, type: 'String', required: true, secret: false, group: 'Connection', order: 2 },
  { key: 'client_secret', label: 'Client secret', description: 'Write-only. Stored in the credential store.', type: 'String', required: true, secret: true, group: 'Credentials', order: 3 },
];

interface ConfigState {
  revision: number;
  verifiedRevision: number | null;
  adoption: string;
  values: Record<string, unknown>;
  secretConfigured: boolean;
}

export interface WorldConnector {
  connector_id: string;
  source_system: string;
  connector_type: string;
  event_type_definitions: EventDefinition[];
  capabilities: string[];
  config: ConfigState;
}

export type TestOutcome = 'succeeded' | 'failed';

/** Releasable latch: lets a test hold a response open to observe a pending state. */
export function gate() {
  let release!: () => void;
  const promise = new Promise<void>(r => { release = r; });
  return { promise, release };
}

export class ConnectorWorld {
  readonly connectors: WorldConnector[] = [];
  catalog: ConnectorTypeEntry[] = [northwindType(), multiChoiceType()];
  /** The id the next registration receives — chosen by the "server", never by the client. */
  nextId = 'c0ffee00-0000-4000-8000-0000000000a5';
  testOutcome: TestOutcome = 'succeeded';
  missingOnDiscovery: string[] = ['nw_customer_snapshot'];
  /** Optional holds, keyed by operation, released by the test. */
  holds: Partial<Record<'catalog' | 'create' | 'save' | 'test' | 'discovery' | 'declare' | 'capabilities' | 'sync', Promise<void>>> = {};
  capabilityFailure = new Set<string>();

  constructor(private readonly api: MockApi) {}

  seed(c: Partial<WorldConnector> & { connector_id: string; source_system: string }): WorldConnector {
    const record: WorldConnector = {
      connector_type: 'erp',
      event_type_definitions: [],
      capabilities: [],
      config: { revision: 1, verifiedRevision: 1, adoption: 'generic_active', values: {}, secretConfigured: true },
      ...c,
    };
    this.connectors.push(record);
    return record;
  }

  byId(id: string) {
    return this.connectors.find(c => c.connector_id === id) ?? null;
  }

  install() {
    const api = this.api;
    api.signInAs('admin');

    api.api('GET', '/v1/connectors', () => ({ json: { data: this.connectors.map(c => this.listItem(c)) } }));

    api.api('GET', '/v1/connector-types', async () => {
      await this.holds.catalog;
      return { json: { data: this.catalog } };
    });

    api.api('POST', '/v1/connectors', async call => {
      await this.holds.create;
      const body = JSON.parse(call.body ?? '{}') as Record<string, unknown>;
      const created = this.seed({
        connector_id: this.nextId,
        source_system: String(body.source_system),
        connector_type: String(body.connector_type),
        event_type_definitions: (body.event_type_definitions as EventDefinition[]) ?? [],
        capabilities: this.catalog.find(t => t.source_system === body.source_system)?.capabilities ?? [],
        config: { revision: 0, verifiedRevision: null, adoption: 'unconfigured', values: {}, secretConfigured: false },
      });
      return { status: 201, json: { data: this.listItem(created) } };
    });

    const id = '([0-9a-f-]{36})';
    const at = (suffix: string) => new RegExp(`^/v1/connectors/${id}${suffix}$`);
    const idOf = (call: RecordedCall) => call.path.split('/')[3];
    const notFound = { status: 404, json: { errors: [{ code: 'NOT_FOUND', message: 'Not found' }] } };

    api.api('GET', at(''), call => {
      const c = this.byId(idOf(call));
      return c ? { json: { data: { ...this.listItem(c), event_type_definitions: c.event_type_definitions } } } : notFound;
    });

    api.api('PUT', at(''), async call => {
      await this.holds.declare;
      const c = this.byId(idOf(call));
      if (!c) return notFound;
      const body = JSON.parse(call.body ?? '{}') as { event_type_definitions?: EventDefinition[] };
      c.event_type_definitions = body.event_type_definitions ?? c.event_type_definitions;
      return { json: { data: { ...this.listItem(c), event_type_definitions: c.event_type_definitions } } };
    });

    api.api('GET', at('/configuration/schema'), call => {
      const c = this.byId(idOf(call));
      if (!c) return notFound;
      return { json: { data: {
        connector_id: c.connector_id, source_system: c.source_system, schema_version: 1, configuration_schema_version: 1,
        adoption_state: c.config.adoption, fields: CONFIG_SCHEMA_FIELDS,
      } } };
    });

    api.api('GET', at('/configuration'), call => {
      const c = this.byId(idOf(call));
      return c ? { json: { data: this.configuration(c) }, headers: { etag: this.etag(c) } } : notFound;
    });

    api.api('PUT', at('/configuration'), async call => {
      await this.holds.save;
      const c = this.byId(idOf(call));
      if (!c) return notFound;
      if (call.headers['if-match'] !== this.etag(c)) return { status: 412, json: { errors: [{ code: 'PRECONDITION_FAILED', message: 'Stale' }] } };
      const body = JSON.parse(call.body ?? '{}') as { values?: Record<string, unknown>; secrets?: { key: string; action: string }[] };
      const values = body.values ?? {};
      const errors = CONFIG_SCHEMA_FIELDS.filter(f => !f.secret && f.required && !values[f.key])
        .map(f => ({ code: 'REQUIRED', message: `${f.label} is required.`, field: f.key }));
      const setsSecret = (body.secrets ?? []).some(s => s.key === 'client_secret' && s.action === 'set');
      if (!c.config.secretConfigured && !setsSecret) {
        errors.push({ code: 'REQUIRED', message: 'Client secret is required.', field: 'client_secret' });
      }
      if (errors.length > 0) return { status: 422, json: { errors } };
      c.config = {
        revision: c.config.revision + 1,
        verifiedRevision: c.config.verifiedRevision,
        adoption: c.config.adoption === 'generic_active' ? 'generic_unverified_update' : 'generic_initial_unverified',
        values: { ...values },
        secretConfigured: c.config.secretConfigured || setsSecret,
      };
      return { json: { data: this.configuration(c) }, headers: { etag: this.etag(c) } };
    });

    api.api('POST', at('/test-connection'), async call => {
      const c = this.byId(idOf(call));
      if (!c) return notFound;
      await this.holds.test;
      const ok = this.testOutcome === 'succeeded';
      if (ok) { c.config.verifiedRevision = c.config.revision; c.config.adoption = 'generic_active'; }
      return { json: { data: this.operation(c, 'test_connection', ok ? 'succeeded' : 'failed', ok ? null : 'The source refused the synthetic credential.', { source_version: null }) } };
    });

    api.api('POST', at('/discovery'), async call => {
      await this.holds.discovery;
      const c = this.byId(idOf(call));
      if (!c) return notFound;
      const declared = new Set(c.event_type_definitions.map(d => d.event_type));
      const missing = this.missingOnDiscovery.filter(t => !declared.has(t));
      return { json: { data: this.operation(c, 'discovery', 'succeeded', null, {
        entities: [], entities_discovered: 5, entities_recommended_for_sync: 3, source_version: null,
        event_type_coverage: missing.length > 0 ? { status: 'incomplete', missing_event_types: missing } : { status: 'covered', missing_event_types: [] },
      }) } };
    });

    api.api('GET', at('/capabilities'), async call => {
      await this.holds.capabilities;
      const c = this.byId(idOf(call));
      if (!c) return notFound;
      if (this.capabilityFailure.has(c.connector_id)) return { status: 500, json: { errors: [{ code: 'INTERNAL', message: 'synthetic failure' }] } };
      return { json: { data: { connector_id: c.connector_id, source_system: c.source_system, connector_type: c.connector_type, capabilities: c.capabilities } } };
    });

    api.api('POST', at('/sync'), async call => {
      await this.holds.sync;
      const c = this.byId(idOf(call));
      if (!c) return notFound;
      return { json: { data: this.operation(c, 'sync', 'succeeded', null, {
        run_id: 'run-synthetic', records_fetched: 4, events_published: 3, duplicates_skipped: 1, failed_records: 0,
      }) } };
    });

    // Odoo's specialised row reads history and its discovery snapshot/detail on mount.
    api.api('GET', at('/sync-history'), () => ({ json: { data: [], pagination: { has_more: false, cursor: null } } }));
    api.api('GET', at('/discovery'), () => notFound);
    api.api('GET', at('/odoo/discovery-detail'), () => notFound);
  }

  private etag(c: WorldConnector) {
    return `"cfg-${c.connector_id.slice(0, 8)}:${c.config.revision}"`;
  }

  private configuration(c: WorldConnector) {
    return {
      connector_id: c.connector_id, source_system: c.source_system, provider_schema_version: 1, configuration_schema_version: 1,
      configuration_revision: c.config.revision, verified_configuration_revision: c.config.verifiedRevision,
      configuration_verified: c.config.verifiedRevision !== null && c.config.verifiedRevision === c.config.revision,
      adoption_state: c.config.adoption, recovery_required: false, values: c.config.values,
      // Write-only: only whether the secret is configured is ever readable.
      secrets_status: 'available', secrets: [{ key: 'client_secret', configured: c.config.secretConfigured }],
    };
  }

  private operation(c: WorldConnector, operation: string, status: string, message: string | null, extra: Record<string, unknown>) {
    return {
      connector_id: c.connector_id, source_system: c.source_system, operation, status,
      started_at: '2026-10-05T10:00:00Z', completed_at: '2026-10-05T10:00:02Z', message, warnings: [], ...extra,
    };
  }

  private listItem(c: WorldConnector) {
    return {
      connector_id: c.connector_id, organization_id: SYNTHETIC_ORG_ID, connector_type: c.connector_type,
      source_system: c.source_system, auth_method: 'oauth2', transport_mode: 'polling', polling_interval_sec: 300,
      version: '9.9-harness', enabled: true, backfill_supported: true, incremental_sync_supported: true,
      data_retention_policy: null, sync_log_retention_days: null,
      created_at: '2026-10-05T09:00:00Z', updated_at: '2026-10-05T09:00:00Z',
      health: {
        health_status: 'healthy', last_successful_sync_at: null, last_error: null,
        events_ingested_today: 0, records_fetched_today: 0, duplicates_skipped_today: 0, consecutive_failures: 0,
      },
    };
  }
}

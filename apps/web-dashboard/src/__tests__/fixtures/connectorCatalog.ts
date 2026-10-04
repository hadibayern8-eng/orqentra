import type { ConnectorType, ConnectorTypeEventDefinition } from '@/types/connectorType';
import type { Connector } from '@/types/connector';

/**
 * AF-2 test catalog entries. Shaped like the AC-0 production entries (Odoo: api_key / polling / a three-event initial
 * declaration inside a larger declarable catalog; Business Central: oauth2 / polling / required = initial = declarable),
 * plus a deliberately FOREIGN entry whose every value differs from production — so a frontend that hard-codes any
 * production name, version, policy or event identifier produces the wrong request against it.
 */

function definition(event_type: string, category: string, subcategory: string): ConnectorTypeEventDefinition {
  return { event_type, default_category: category, default_subcategory: subcategory, default_severity: 'info', default_ai_tags: [] };
}

export function odooLikeType(): ConnectorType {
  const created = definition('sale_order_created', 'commercial', 'sales');
  const confirmed = definition('sale_order_confirmed', 'commercial', 'sales');
  const cancelled = definition('sale_order_cancelled', 'commercial', 'sales');
  return {
    source_system: 'odoo',
    display_name: 'Odoo',
    connector_type: 'erp',
    capabilities: ['test_connection', 'discovery', 'sync', 'backfill', 'incremental_sync', 'polling'],
    auth_methods: ['api_key'],
    transport_modes: ['polling'],
    default_polling_interval_sec: 300,
    declarable_event_types: [
      definition('customer_snapshot', 'master_data', 'partner'),
      definition('product_snapshot', 'master_data', 'product'),
      cancelled, confirmed, created,
      definition('opportunity_lost', 'commercial', 'crm'),
    ],
    required_event_types: [],
    initial_event_type_definitions: [cancelled, confirmed, created],
    registration_defaults: {
      retry_policy: { max_retries: 3, backoff_strategy: 'exponential', dlq_topic: 'orqentra.dlq.pipeline' },
      rate_limit_policy: { max_requests_per_minute: 60, burst_ceiling: 10 },
      ues_mapping: {},
      version: '17.0',
      backfill_supported: true,
      incremental_sync_supported: true,
    },
  };
}

export function businessCentralLikeType(): ConnectorType {
  const orders = definition('sales_order_upserted', 'commercial', 'sales_order');
  const ledger = definition('inventory_ledger_entry_upserted', 'inventory', 'item_ledger_entry');
  return {
    source_system: 'dynamics365_business_central',
    display_name: 'Microsoft Dynamics 365 Business Central',
    connector_type: 'erp',
    capabilities: ['discovery', 'incremental_sync', 'sync', 'test_connection'],
    auth_methods: ['oauth2'],
    transport_modes: ['polling'],
    default_polling_interval_sec: 300,
    declarable_event_types: [orders, ledger],
    required_event_types: ['inventory_ledger_entry_upserted', 'sales_order_upserted'],
    initial_event_type_definitions: [orders, ledger],
    registration_defaults: {
      retry_policy: { max_retries: 3, backoff_strategy: 'exponential', dlq_topic: 'orqentra.dlq.pipeline' },
      rate_limit_policy: { max_requests_per_minute: 60, burst_ceiling: 10 },
      ues_mapping: {},
      version: 'v2.0',
      backfill_supported: false,
      incremental_sync_supported: true,
    },
  };
}

/** Every value non-production: two auth methods, two transports, odd defaults, a required type and an optional one. */
export function foreignType(): ConnectorType {
  const pulse = definition('zz_pulse_recorded', 'telemetry', 'pulse');
  const alarm = definition('zz_alarm_raised', 'operations', 'alarm');
  const extra = definition('zz_extra_observed', 'operations', 'extra');
  return {
    source_system: 'zeta_system',
    display_name: 'Zeta Source',
    connector_type: 'industrial',
    capabilities: ['sync'],
    auth_methods: ['mtls', 'basic'],
    transport_modes: ['webhook', 'polling'],
    default_polling_interval_sec: 917,
    declarable_event_types: [alarm, pulse, extra],
    required_event_types: ['zz_alarm_raised'],
    initial_event_type_definitions: [pulse, alarm],
    registration_defaults: {
      retry_policy: { max_retries: 7, backoff_strategy: 'linear', dlq_topic: 'zeta.dead.letters' },
      rate_limit_policy: { max_requests_per_minute: 13, burst_ceiling: 2 },
      ues_mapping: { zz_pulse_recorded: { entity_id: 'pulse.id' } },
      version: 'zz-9.1',
      backfill_supported: false,
      incremental_sync_supported: false,
    },
  };
}

export const FORBIDDEN_REQUEST_FIELDS = [
  'credential_ref', 'organization_id', 'connector_id', 'enabled', 'health', 'created_at', 'updated_at',
  'display_name', 'capabilities', 'auth_methods', 'transport_modes', 'declarable_event_types',
  'required_event_types', 'initial_event_type_definitions', 'registration_defaults', 'default_polling_interval_sec',
];

export function createdConnector(connector_id: string, source_system: string): Connector {
  return {
    connector_id,
    organization_id: 'org-from-token',
    connector_type: 'erp',
    source_system,
    auth_method: 'api_key',
    transport_mode: 'polling',
    polling_interval_sec: 300,
    version: '1',
    enabled: true,
    backfill_supported: false,
    incremental_sync_supported: false,
    data_retention_policy: null,
    sync_log_retention_days: null,
    created_at: '2026-10-04T00:00:00Z',
    updated_at: '2026-10-04T00:00:00Z',
    health: {
      health_status: 'healthy',
      last_successful_sync_at: null,
      last_error: null,
      events_ingested_today: 0,
      records_fetched_today: 0,
      duplicates_skipped_today: 0,
      consecutive_failures: 0,
    },
  };
}

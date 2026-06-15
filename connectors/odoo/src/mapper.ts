import {
  OdooSaleOrder,
  OdooStockQuant,
  OdooPurchaseOrder,
  OdooAccountMove,
  OdooIrLogging,
  OdooStockPicking,
  OdooStockInventoryLine,
} from './types';

/**
 * Connector-populated portion of a raw UES event sent to orqentra-ingest.
 *
 * source_idempotency_key is intentionally absent — orqentra-ingest is the
 * only service that generates it, using source_record_id + source_record_model
 * + source_event_type + event_time + connector_id as input.
 */
export interface OdooRawEvent {
  source_system: 'odoo';
  /** Odoo numeric record ID as a string, e.g. "1042". */
  source_record_id: string;
  /** Odoo model name, e.g. "sale.order", "stock.quant". */
  source_record_model: string;
  /** Connector event type, e.g. "order_created". Matches event_type_definitions. */
  source_event_type: string;
  connector_id: string;
  organization_id: string;
  event_time: string;
  source_raw: string | null;
  source_category: 'business_system';
  department: string | null;
  location: string | null;
  category: string;
  subcategory: string;
  preliminary_severity: string;
  entities: RawEntity[];
  payload: Record<string, unknown>;
}

export interface RawEntity {
  type: string;
  canonical_id: string;
  name: string;
  role: 'causal' | 'affected' | 'notified';
}

/** Per-call context injected by the polling/webhook layer. */
export interface MapperContext {
  connector_id: string;
  organization_id: string;
}

// ---------------------------------------------------------------------------
// Per-event-type mappers
// ---------------------------------------------------------------------------

export function mapOrderCreated(record: OdooSaleOrder, ctx: MapperContext): OdooRawEvent {
  return {
    source_system: 'odoo',
    source_record_id: String(record.id),
    source_record_model: 'sale.order',
    source_event_type: 'order_created',
    connector_id: ctx.connector_id,
    organization_id: ctx.organization_id,
    event_time: record.date_order,
    source_raw: record.name,
    source_category: 'business_system',
    department: record.team_id?.name ?? null,
    location: record.warehouse_id.name,
    category: 'financial',
    subcategory: 'order_created',
    preliminary_severity: 'info',
    entities: [
      {
        type: 'customer',
        canonical_id: `odoo:partner:${record.partner_id.id}`,
        name: record.partner_id.name,
        role: 'causal',
      },
      ...record.order_line.slice(0, 1).map((line) => ({
        type: 'product',
        canonical_id: `odoo:product:${line.product_id.id}`,
        name: line.product_id.name,
        role: 'affected' as const,
      })),
    ],
    payload: {
      order_name: record.name,
      state: record.state,
      amount_total: record.amount_total,
      currency: record.currency_id.name,
      customer_id: record.partner_id.id,
      customer_name: record.partner_id.name,
      warehouse: record.warehouse_id.name,
      line_count: record.order_line.length,
      salesperson: record.user_id?.name ?? null,
    },
  };
}

export function mapInventoryThreshold(record: OdooStockQuant, ctx: MapperContext): OdooRawEvent {
  return {
    source_system: 'odoo',
    source_record_id: String(record.id),
    source_record_model: 'stock.quant',
    source_event_type: 'inventory_threshold',
    connector_id: ctx.connector_id,
    organization_id: ctx.organization_id,
    event_time: record.write_date,
    source_raw: record.product_id.name,
    source_category: 'business_system',
    department: record.location_id.name,
    location: record.location_id.name,
    category: 'operational',
    subcategory: 'inventory_threshold',
    preliminary_severity: 'warning',
    entities: [
      {
        type: 'product',
        canonical_id: `odoo:product:${record.product_id.id}`,
        name: record.product_id.name,
        role: 'affected',
      },
      {
        type: 'location',
        canonical_id: `odoo:location:${record.location_id.id}`,
        name: record.location_id.name,
        role: 'affected',
      },
    ],
    payload: {
      product_id: record.product_id.id,
      product_name: record.product_id.name,
      qty_on_hand: record.qty_on_hand,
      virtual_available: record.virtual_available,
      reserved_quantity: record.reserved_quantity,
      reorder_min_qty: record.reorder_min_qty,
      location: record.location_id.name,
      unit: record.product_id.uom_id.name,
    },
  };
}

export function mapSupplierDelay(record: OdooPurchaseOrder, ctx: MapperContext): OdooRawEvent {
  return {
    source_system: 'odoo',
    source_record_id: String(record.id),
    source_record_model: 'purchase.order',
    source_event_type: 'supplier_delay',
    connector_id: ctx.connector_id,
    organization_id: ctx.organization_id,
    event_time: record.date_planned,
    source_raw: record.name,
    source_category: 'business_system',
    department: record.picking_type_id.warehouse_id.name,
    location: record.picking_type_id.warehouse_id.name,
    category: 'operational',
    subcategory: 'supplier_delay',
    preliminary_severity: record.delay_days >= 7 ? 'high' : 'warning',
    entities: [
      {
        type: 'supplier',
        canonical_id: `odoo:partner:${record.partner_id.id}`,
        name: record.partner_id.name,
        role: 'causal',
      },
    ],
    payload: {
      po_name: record.name,
      vendor_id: record.partner_id.id,
      vendor_name: record.partner_id.name,
      date_planned: record.date_planned,
      date_approve: record.date_approve,
      delay_days: record.delay_days,
      amount_total: record.amount_total,
      currency: record.currency_id.name,
      state: record.state,
    },
  };
}

export function mapPaymentFailed(record: OdooAccountMove, ctx: MapperContext): OdooRawEvent {
  return {
    source_system: 'odoo',
    source_record_id: String(record.id),
    source_record_model: 'account.move',
    source_event_type: 'payment_failed',
    connector_id: ctx.connector_id,
    organization_id: ctx.organization_id,
    event_time: record.invoice_date,
    source_raw: record.name,
    source_category: 'business_system',
    department: record.journal_id.name,
    location: null,
    category: 'financial',
    subcategory: 'payment_failure',
    preliminary_severity: 'high',
    entities: [
      {
        type: 'customer',
        canonical_id: `odoo:partner:${record.partner_id.id}`,
        name: record.partner_id.name,
        role: 'causal',
      },
      {
        type: 'invoice',
        canonical_id: `odoo:account_move:${record.id}`,
        name: record.name,
        role: 'affected',
      },
    ],
    payload: {
      invoice_name: record.name,
      customer_id: record.partner_id.id,
      customer_name: record.partner_id.name,
      amount_total: record.amount_total,
      amount_residual: record.amount_residual,
      currency: record.currency_id.name,
      payment_state: record.payment_state,
      failure_reason: record.narration,
    },
  };
}

export function mapSyncFailure(record: OdooIrLogging, ctx: MapperContext): OdooRawEvent {
  return {
    source_system: 'odoo',
    source_record_id: String(record.id),
    source_record_model: 'ir.logging',
    source_event_type: 'sync_failure',
    connector_id: ctx.connector_id,
    organization_id: ctx.organization_id,
    event_time: record.create_date,
    source_raw: record.name,
    source_category: 'business_system',
    department: null,
    location: null,
    category: 'system',
    subcategory: 'sync_failure',
    preliminary_severity: record.level === 'CRITICAL' ? 'critical' : 'high',
    entities: [
      {
        type: 'system',
        canonical_id: `odoo:system:${record.dbname}`,
        name: `Odoo (${record.dbname})`,
        role: 'affected',
      },
    ],
    payload: {
      error_message: record.message,
      func: record.func,
      path: record.path,
      line: record.line,
      log_level: record.level,
      log_type: record.type,
    },
  };
}

export function mapDeliveryDelay(record: OdooStockPicking, ctx: MapperContext): OdooRawEvent {
  return {
    source_system: 'odoo',
    source_record_id: String(record.id),
    source_record_model: 'stock.picking',
    source_event_type: 'delivery_delay',
    connector_id: ctx.connector_id,
    organization_id: ctx.organization_id,
    event_time: record.scheduled_date,
    source_raw: record.name,
    source_category: 'business_system',
    department: record.picking_type_id.name,
    location: record.location_dest_id.name,
    category: 'operational',
    subcategory: 'delivery_delay',
    preliminary_severity: record.delay_days >= 5 ? 'high' : 'warning',
    entities: [
      ...(record.carrier_id
        ? [
            {
              type: 'carrier',
              canonical_id: `odoo:carrier:${record.carrier_id.id}`,
              name: record.carrier_id.name,
              role: 'causal' as const,
            },
          ]
        : []),
      {
        type: 'delivery',
        canonical_id: `odoo:stock_picking:${record.id}`,
        name: record.name,
        role: 'affected' as const,
      },
    ],
    payload: {
      picking_name: record.name,
      origin: record.origin,
      partner_id: record.partner_id?.id ?? null,
      partner_name: record.partner_id?.name ?? null,
      carrier_id: record.carrier_id?.id ?? null,
      carrier_name: record.carrier_id?.name ?? null,
      scheduled_date: record.scheduled_date,
      delay_days: record.delay_days,
      state: record.state,
    },
  };
}

export function mapInvoiceOverdue(record: OdooAccountMove, ctx: MapperContext): OdooRawEvent {
  return {
    source_system: 'odoo',
    source_record_id: String(record.id),
    source_record_model: 'account.move',
    source_event_type: 'invoice_overdue',
    connector_id: ctx.connector_id,
    organization_id: ctx.organization_id,
    event_time: record.invoice_date_due,
    source_raw: record.name,
    source_category: 'business_system',
    department: record.journal_id.name,
    location: null,
    category: 'financial',
    subcategory: 'invoice_overdue',
    preliminary_severity: record.overdue_days >= 30 ? 'high' : 'warning',
    entities: [
      {
        type: 'customer',
        canonical_id: `odoo:partner:${record.partner_id.id}`,
        name: record.partner_id.name,
        role: 'causal',
      },
      {
        type: 'invoice',
        canonical_id: `odoo:account_move:${record.id}`,
        name: record.name,
        role: 'affected',
      },
    ],
    payload: {
      invoice_name: record.name,
      customer_id: record.partner_id.id,
      customer_name: record.partner_id.name,
      invoice_date: record.invoice_date,
      invoice_date_due: record.invoice_date_due,
      amount_total: record.amount_total,
      amount_residual: record.amount_residual,
      currency: record.currency_id.name,
      overdue_days: record.overdue_days,
      payment_state: record.payment_state,
    },
  };
}

export function mapStockMismatch(record: OdooStockInventoryLine, ctx: MapperContext): OdooRawEvent {
  return {
    source_system: 'odoo',
    source_record_id: String(record.id),
    source_record_model: 'stock.inventory.line',
    source_event_type: 'stock_mismatch',
    connector_id: ctx.connector_id,
    organization_id: ctx.organization_id,
    event_time: record.date,
    source_raw: record.product_id.name,
    source_category: 'business_system',
    department: record.location_id.name,
    location: record.location_id.name,
    category: 'operational',
    subcategory: 'stock_mismatch',
    preliminary_severity: Math.abs(record.difference_qty) >= 10 ? 'high' : 'warning',
    entities: [
      {
        type: 'product',
        canonical_id: `odoo:product:${record.product_id.id}`,
        name: record.product_id.name,
        role: 'affected',
      },
      {
        type: 'location',
        canonical_id: `odoo:location:${record.location_id.id}`,
        name: record.location_id.name,
        role: 'affected',
      },
    ],
    payload: {
      product_id: record.product_id.id,
      product_name: record.product_id.name,
      location: record.location_id.name,
      theoretical_qty: record.theoretical_qty,
      counted_qty: record.product_qty,
      difference_qty: record.difference_qty,
      unit: record.product_id.uom_id.name,
      state: record.state,
    },
  };
}

// ---------------------------------------------------------------------------
// Dispatch
// ---------------------------------------------------------------------------

export type MappableRecord =
  | { eventType: 'order_created'; record: OdooSaleOrder }
  | { eventType: 'inventory_threshold'; record: OdooStockQuant }
  | { eventType: 'supplier_delay'; record: OdooPurchaseOrder }
  | { eventType: 'payment_failed'; record: OdooAccountMove }
  | { eventType: 'sync_failure'; record: OdooIrLogging }
  | { eventType: 'delivery_delay'; record: OdooStockPicking }
  | { eventType: 'invoice_overdue'; record: OdooAccountMove }
  | { eventType: 'stock_mismatch'; record: OdooStockInventoryLine };

export function mapToRawEvent(input: MappableRecord, ctx: MapperContext): OdooRawEvent {
  switch (input.eventType) {
    case 'order_created':
      return mapOrderCreated(input.record, ctx);
    case 'inventory_threshold':
      return mapInventoryThreshold(input.record, ctx);
    case 'supplier_delay':
      return mapSupplierDelay(input.record, ctx);
    case 'payment_failed':
      return mapPaymentFailed(input.record, ctx);
    case 'sync_failure':
      return mapSyncFailure(input.record, ctx);
    case 'delivery_delay':
      return mapDeliveryDelay(input.record, ctx);
    case 'invoice_overdue':
      return mapInvoiceOverdue(input.record, ctx);
    case 'stock_mismatch':
      return mapStockMismatch(input.record, ctx);
  }
}

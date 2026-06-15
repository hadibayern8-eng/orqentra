import {
  mapOrderCreated,
  mapInventoryThreshold,
  mapSupplierDelay,
  mapPaymentFailed,
  mapSyncFailure,
  mapDeliveryDelay,
  mapInvoiceOverdue,
  mapStockMismatch,
  mapToRawEvent,
  type MapperContext,
} from '../src/mapper';
import type {
  OdooSaleOrder,
  OdooStockQuant,
  OdooPurchaseOrder,
  OdooAccountMove,
  OdooIrLogging,
  OdooStockPicking,
  OdooStockInventoryLine,
} from '../src/types';

import salesOrderFixture from './fixtures/sales-order.json';
import invoiceFixture from './fixtures/invoice.json';
import inventoryQuantFixture from './fixtures/inventory-quant.json';
import purchaseOrderFixture from './fixtures/purchase-order.json';

const CTX: MapperContext = {
  connector_id: 'conn-odoo-test-001',
  organization_id: 'org-test-abc',
};

// ---------------------------------------------------------------------------
// Helper builders
// ---------------------------------------------------------------------------

function makeSaleOrder(overrides: Partial<OdooSaleOrder> = {}): OdooSaleOrder {
  return { ...(salesOrderFixture as OdooSaleOrder), ...overrides };
}

function makeStockQuant(overrides: Partial<OdooStockQuant> = {}): OdooStockQuant {
  return { ...(inventoryQuantFixture as OdooStockQuant), ...overrides };
}

function makePurchaseOrder(overrides: Partial<OdooPurchaseOrder> = {}): OdooPurchaseOrder {
  return { ...(purchaseOrderFixture as OdooPurchaseOrder), ...overrides };
}

function makeAccountMove(overrides: Partial<OdooAccountMove> = {}): OdooAccountMove {
  return { ...(invoiceFixture as OdooAccountMove), ...overrides };
}

function makeIrLogging(overrides: Partial<OdooIrLogging> = {}): OdooIrLogging {
  return {
    id: 9001,
    name: 'odoo.addons.sale.sync',
    level: 'ERROR',
    message: 'Upstream ERP sync failed: connection timed out',
    func: 'sync_sale_orders',
    path: 'odoo/addons/sale/models/sale.py',
    line: 412,
    type: 'server',
    create_date: '2026-06-01T11:00:00.000Z',
    dbname: 'orqentra_demo',
    ...overrides,
  };
}

function makeStockPicking(overrides: Partial<OdooStockPicking> = {}): OdooStockPicking {
  return {
    id: 3301,
    name: 'WH/OUT/03301',
    state: 'assigned',
    picking_type_id: { id: 3, name: 'Delivery Orders' },
    picking_type_code: 'outgoing',
    partner_id: { id: 87, name: 'Acme Industries Ltd' },
    origin: 'SO/2026/01042',
    carrier_id: { id: 5, name: 'FedEx Express' },
    scheduled_date: '2026-05-28T00:00:00.000Z',
    date_done: null,
    delay_days: 4,
    location_id: { id: 8, name: 'WH/Stock' },
    location_dest_id: { id: 9, name: 'Customers' },
    company_id: { id: 1, name: 'Orqentra Demo Corp' },
    ...overrides,
  };
}

function makeStockInventoryLine(overrides: Partial<OdooStockInventoryLine> = {}): OdooStockInventoryLine {
  return {
    id: 4401,
    product_id: {
      id: 55,
      name: 'Industrial Pump Model X500',
      uom_id: { id: 1, name: 'Units' },
    },
    location_id: { id: 8, name: 'WH/Stock' },
    theoretical_qty: 25,
    product_qty: 18,
    difference_qty: -7,
    state: 'done',
    date: '2026-06-01T14:00:00.000Z',
    company_id: { id: 1, name: 'Orqentra Demo Corp' },
    ...overrides,
  };
}

// ---------------------------------------------------------------------------
// Shared invariant assertions
// ---------------------------------------------------------------------------

function assertCoreInvariants(
  result: ReturnType<typeof mapOrderCreated>,
  eventType: string,
): void {
  expect(result.source_system).toBe('odoo');
  expect(result.source_category).toBe('business_system');
  expect(result.connector_id).toBe(CTX.connector_id);
  expect(result.organization_id).toBe(CTX.organization_id);
  // source identity fields — ingest uses these to generate source_idempotency_key
  expect(typeof result.source_record_id).toBe('string');
  expect(result.source_record_id.length).toBeGreaterThan(0);
  expect(typeof result.source_record_model).toBe('string');
  expect(result.source_record_model.length).toBeGreaterThan(0);
  expect(result.source_event_type).toBe(eventType);
  // source_idempotency_key must NOT be present — owned by orqentra-ingest
  expect(result).not.toHaveProperty('source_idempotency_key');
  expect(typeof result.event_time).toBe('string');
  expect(result.entities.length).toBeGreaterThanOrEqual(1);
  expect(result.payload).toBeDefined();
  // pipeline-assigned fields must not be present
  expect(result).not.toHaveProperty('final_severity');
  expect(result).not.toHaveProperty('anomaly_score');
  expect(result).not.toHaveProperty('event_id');
  expect(result).not.toHaveProperty('processing_time');
}

// ---------------------------------------------------------------------------
// order_created
// ---------------------------------------------------------------------------

describe('mapOrderCreated', () => {
  it('sets category = financial, subcategory = order_created', () => {
    const result = mapOrderCreated(makeSaleOrder(), CTX);
    expect(result.category).toBe('financial');
    expect(result.subcategory).toBe('order_created');
  });

  it('sets preliminary_severity = info', () => {
    const result = mapOrderCreated(makeSaleOrder(), CTX);
    expect(result.preliminary_severity).toBe('info');
  });

  it('maps event_time from date_order', () => {
    const result = mapOrderCreated(makeSaleOrder(), CTX);
    expect(result.event_time).toBe('2026-06-01T09:15:00.000Z');
  });

  it('maps source_raw from order name', () => {
    const result = mapOrderCreated(makeSaleOrder(), CTX);
    expect(result.source_raw).toBe('SO/2026/01042');
  });

  it('includes customer entity with role causal', () => {
    const result = mapOrderCreated(makeSaleOrder(), CTX);
    const customer = result.entities.find((e) => e.type === 'customer');
    expect(customer).toBeDefined();
    expect(customer?.role).toBe('causal');
    expect(customer?.canonical_id).toBe('odoo:partner:87');
    expect(customer?.name).toBe('Acme Industries Ltd');
  });

  it('includes first product entity with role affected', () => {
    const result = mapOrderCreated(makeSaleOrder(), CTX);
    const product = result.entities.find((e) => e.type === 'product');
    expect(product).toBeDefined();
    expect(product?.role).toBe('affected');
  });

  it('puts amount_total and currency in payload', () => {
    const result = mapOrderCreated(makeSaleOrder(), CTX);
    expect(result.payload.amount_total).toBe(45600);
    expect(result.payload.currency).toBe('USD');
  });

  it('puts line_count in payload', () => {
    const result = mapOrderCreated(makeSaleOrder(), CTX);
    expect(result.payload.line_count).toBe(2);
  });

  it('sets department from team_id when present', () => {
    const result = mapOrderCreated(makeSaleOrder(), CTX);
    expect(result.department).toBe('Enterprise Sales');
  });

  it('sets department to null when team_id is absent', () => {
    const result = mapOrderCreated(makeSaleOrder({ team_id: null }), CTX);
    expect(result.department).toBeNull();
  });

  it('passes core invariants', () => {
    assertCoreInvariants(mapOrderCreated(makeSaleOrder(), CTX), 'order_created');
  });
});

// ---------------------------------------------------------------------------
// inventory_threshold
// ---------------------------------------------------------------------------

describe('mapInventoryThreshold', () => {
  it('sets category = operational, subcategory = inventory_threshold', () => {
    const result = mapInventoryThreshold(makeStockQuant(), CTX);
    expect(result.category).toBe('operational');
    expect(result.subcategory).toBe('inventory_threshold');
  });

  it('sets preliminary_severity = warning', () => {
    const result = mapInventoryThreshold(makeStockQuant(), CTX);
    expect(result.preliminary_severity).toBe('warning');
  });

  it('maps event_time from write_date', () => {
    const result = mapInventoryThreshold(makeStockQuant(), CTX);
    expect(result.event_time).toBe('2026-06-01T07:45:00.000Z');
  });

  it('includes product entity with role affected', () => {
    const result = mapInventoryThreshold(makeStockQuant(), CTX);
    const product = result.entities.find((e) => e.type === 'product');
    expect(product).toBeDefined();
    expect(product?.canonical_id).toBe('odoo:product:55');
  });

  it('includes location entity with role affected', () => {
    const result = mapInventoryThreshold(makeStockQuant(), CTX);
    const loc = result.entities.find((e) => e.type === 'location');
    expect(loc).toBeDefined();
    expect(loc?.canonical_id).toBe('odoo:location:8');
  });

  it('puts qty_on_hand and reorder_min_qty in payload', () => {
    const result = mapInventoryThreshold(makeStockQuant(), CTX);
    expect(result.payload.qty_on_hand).toBe(3);
    expect(result.payload.reorder_min_qty).toBe(10);
  });

  it('puts unit of measure in payload', () => {
    const result = mapInventoryThreshold(makeStockQuant(), CTX);
    expect(result.payload.unit).toBe('Units');
  });

  it('passes core invariants', () => {
    assertCoreInvariants(mapInventoryThreshold(makeStockQuant(), CTX), 'inventory_threshold');
  });
});

// ---------------------------------------------------------------------------
// supplier_delay
// ---------------------------------------------------------------------------

describe('mapSupplierDelay', () => {
  it('sets category = operational, subcategory = supplier_delay', () => {
    const result = mapSupplierDelay(makePurchaseOrder(), CTX);
    expect(result.category).toBe('operational');
    expect(result.subcategory).toBe('supplier_delay');
  });

  it('sets preliminary_severity = warning for < 7 day delay', () => {
    const result = mapSupplierDelay(makePurchaseOrder({ delay_days: 3 }), CTX);
    expect(result.preliminary_severity).toBe('warning');
  });

  it('escalates to high for >= 7 day delay', () => {
    const result = mapSupplierDelay(makePurchaseOrder({ delay_days: 7 }), CTX);
    expect(result.preliminary_severity).toBe('high');
  });

  it('includes supplier entity with role causal', () => {
    const result = mapSupplierDelay(makePurchaseOrder(), CTX);
    const supplier = result.entities.find((e) => e.type === 'supplier');
    expect(supplier?.role).toBe('causal');
    expect(supplier?.canonical_id).toBe('odoo:partner:204');
  });

  it('puts delay_days and vendor_name in payload', () => {
    const result = mapSupplierDelay(makePurchaseOrder(), CTX);
    expect(result.payload.delay_days).toBe(12);
    expect(result.payload.vendor_name).toBe('Global Hydraulics Supply Co');
  });

  it('passes core invariants', () => {
    assertCoreInvariants(mapSupplierDelay(makePurchaseOrder(), CTX), 'supplier_delay');
  });
});

// ---------------------------------------------------------------------------
// payment_failed
// ---------------------------------------------------------------------------

describe('mapPaymentFailed', () => {
  it('sets category = financial, subcategory = payment_failure', () => {
    const result = mapPaymentFailed(makeAccountMove(), CTX);
    expect(result.category).toBe('financial');
    expect(result.subcategory).toBe('payment_failure');
  });

  it('sets preliminary_severity = high', () => {
    const result = mapPaymentFailed(makeAccountMove(), CTX);
    expect(result.preliminary_severity).toBe('high');
  });

  it('includes customer entity (causal) and invoice entity (affected)', () => {
    const result = mapPaymentFailed(makeAccountMove(), CTX);
    const customer = result.entities.find((e) => e.type === 'customer');
    const invoice = result.entities.find((e) => e.type === 'invoice');
    expect(customer?.role).toBe('causal');
    expect(invoice?.role).toBe('affected');
    expect(invoice?.canonical_id).toBe('odoo:account_move:2201');
  });

  it('puts payment_state and amount_residual in payload', () => {
    const result = mapPaymentFailed(makeAccountMove(), CTX);
    expect(result.payload.payment_state).toBe('not_paid');
    expect(result.payload.amount_residual).toBe(45600);
  });

  it('passes core invariants', () => {
    assertCoreInvariants(mapPaymentFailed(makeAccountMove(), CTX), 'payment_failed');
  });
});

// ---------------------------------------------------------------------------
// sync_failure
// ---------------------------------------------------------------------------

describe('mapSyncFailure', () => {
  it('sets category = system, subcategory = sync_failure', () => {
    const result = mapSyncFailure(makeIrLogging(), CTX);
    expect(result.category).toBe('system');
    expect(result.subcategory).toBe('sync_failure');
  });

  it('sets preliminary_severity = high for ERROR level', () => {
    const result = mapSyncFailure(makeIrLogging({ level: 'ERROR' }), CTX);
    expect(result.preliminary_severity).toBe('high');
  });

  it('escalates to critical for CRITICAL level', () => {
    const result = mapSyncFailure(makeIrLogging({ level: 'CRITICAL' }), CTX);
    expect(result.preliminary_severity).toBe('critical');
  });

  it('includes system entity with role affected', () => {
    const result = mapSyncFailure(makeIrLogging(), CTX);
    const sys = result.entities.find((e) => e.type === 'system');
    expect(sys?.role).toBe('affected');
    expect(sys?.canonical_id).toBe('odoo:system:orqentra_demo');
  });

  it('puts error_message and log_level in payload', () => {
    const result = mapSyncFailure(makeIrLogging(), CTX);
    expect(result.payload.error_message).toBe('Upstream ERP sync failed: connection timed out');
    expect(result.payload.log_level).toBe('ERROR');
  });

  it('passes core invariants', () => {
    assertCoreInvariants(mapSyncFailure(makeIrLogging(), CTX), 'sync_failure');
  });
});

// ---------------------------------------------------------------------------
// delivery_delay
// ---------------------------------------------------------------------------

describe('mapDeliveryDelay', () => {
  it('sets category = operational, subcategory = delivery_delay', () => {
    const result = mapDeliveryDelay(makeStockPicking(), CTX);
    expect(result.category).toBe('operational');
    expect(result.subcategory).toBe('delivery_delay');
  });

  it('sets preliminary_severity = warning for < 5 day delay', () => {
    const result = mapDeliveryDelay(makeStockPicking({ delay_days: 4 }), CTX);
    expect(result.preliminary_severity).toBe('warning');
  });

  it('escalates to high for >= 5 day delay', () => {
    const result = mapDeliveryDelay(makeStockPicking({ delay_days: 5 }), CTX);
    expect(result.preliminary_severity).toBe('high');
  });

  it('includes carrier entity (causal) and delivery entity (affected)', () => {
    const result = mapDeliveryDelay(makeStockPicking(), CTX);
    const carrier = result.entities.find((e) => e.type === 'carrier');
    const delivery = result.entities.find((e) => e.type === 'delivery');
    expect(carrier?.role).toBe('causal');
    expect(carrier?.canonical_id).toBe('odoo:carrier:5');
    expect(delivery?.role).toBe('affected');
  });

  it('omits carrier entity when carrier_id is null', () => {
    const result = mapDeliveryDelay(makeStockPicking({ carrier_id: null }), CTX);
    const carrier = result.entities.find((e) => e.type === 'carrier');
    expect(carrier).toBeUndefined();
  });

  it('puts delay_days and origin in payload', () => {
    const result = mapDeliveryDelay(makeStockPicking(), CTX);
    expect(result.payload.delay_days).toBe(4);
    expect(result.payload.origin).toBe('SO/2026/01042');
  });

  it('passes core invariants', () => {
    assertCoreInvariants(mapDeliveryDelay(makeStockPicking(), CTX), 'delivery_delay');
  });
});

// ---------------------------------------------------------------------------
// invoice_overdue
// ---------------------------------------------------------------------------

describe('mapInvoiceOverdue', () => {
  it('sets category = financial, subcategory = invoice_overdue', () => {
    const result = mapInvoiceOverdue(makeAccountMove(), CTX);
    expect(result.category).toBe('financial');
    expect(result.subcategory).toBe('invoice_overdue');
  });

  it('sets preliminary_severity = warning for < 30 overdue days', () => {
    const result = mapInvoiceOverdue(makeAccountMove({ overdue_days: 23 }), CTX);
    expect(result.preliminary_severity).toBe('warning');
  });

  it('escalates to high for >= 30 overdue days', () => {
    const result = mapInvoiceOverdue(makeAccountMove({ overdue_days: 30 }), CTX);
    expect(result.preliminary_severity).toBe('high');
  });

  it('maps event_time from invoice_date_due', () => {
    const result = mapInvoiceOverdue(makeAccountMove(), CTX);
    expect(result.event_time).toBe('2026-05-15T00:00:00.000Z');
  });

  it('puts overdue_days and amount_residual in payload', () => {
    const result = mapInvoiceOverdue(makeAccountMove(), CTX);
    expect(result.payload.overdue_days).toBe(23);
    expect(result.payload.amount_residual).toBe(45600);
  });

  it('passes core invariants', () => {
    assertCoreInvariants(mapInvoiceOverdue(makeAccountMove(), CTX), 'invoice_overdue');
  });
});

// ---------------------------------------------------------------------------
// stock_mismatch
// ---------------------------------------------------------------------------

describe('mapStockMismatch', () => {
  it('sets category = operational, subcategory = stock_mismatch', () => {
    const result = mapStockMismatch(makeStockInventoryLine(), CTX);
    expect(result.category).toBe('operational');
    expect(result.subcategory).toBe('stock_mismatch');
  });

  it('sets preliminary_severity = warning for |difference| < 10', () => {
    const result = mapStockMismatch(makeStockInventoryLine({ difference_qty: -7 }), CTX);
    expect(result.preliminary_severity).toBe('warning');
  });

  it('escalates to high for |difference| >= 10', () => {
    const result = mapStockMismatch(makeStockInventoryLine({ difference_qty: -10 }), CTX);
    expect(result.preliminary_severity).toBe('high');
  });

  it('includes product entity and location entity both as affected', () => {
    const result = mapStockMismatch(makeStockInventoryLine(), CTX);
    const product = result.entities.find((e) => e.type === 'product');
    const loc = result.entities.find((e) => e.type === 'location');
    expect(product?.role).toBe('affected');
    expect(loc?.role).toBe('affected');
  });

  it('puts theoretical_qty, counted_qty, and difference_qty in payload', () => {
    const result = mapStockMismatch(makeStockInventoryLine(), CTX);
    expect(result.payload.theoretical_qty).toBe(25);
    expect(result.payload.counted_qty).toBe(18);
    expect(result.payload.difference_qty).toBe(-7);
  });

  it('passes core invariants', () => {
    assertCoreInvariants(mapStockMismatch(makeStockInventoryLine(), CTX), 'stock_mismatch');
  });
});

// ---------------------------------------------------------------------------
// source identity fields
// (orqentra-ingest consumes these to generate source_idempotency_key)
// ---------------------------------------------------------------------------

describe('source identity fields', () => {
  it('source_record_id is the Odoo record ID as a string', () => {
    const result = mapOrderCreated(makeSaleOrder(), CTX);
    expect(result.source_record_id).toBe('1042');
  });

  it('source_record_model is sale.order for order_created', () => {
    const result = mapOrderCreated(makeSaleOrder(), CTX);
    expect(result.source_record_model).toBe('sale.order');
  });

  it('source_record_model is stock.quant for inventory_threshold', () => {
    const result = mapInventoryThreshold(makeStockQuant(), CTX);
    expect(result.source_record_model).toBe('stock.quant');
  });

  it('source_record_model is purchase.order for supplier_delay', () => {
    const result = mapSupplierDelay(makePurchaseOrder(), CTX);
    expect(result.source_record_model).toBe('purchase.order');
  });

  it('source_record_model is account.move for payment_failed', () => {
    const result = mapPaymentFailed(makeAccountMove(), CTX);
    expect(result.source_record_model).toBe('account.move');
  });

  it('source_record_model is ir.logging for sync_failure', () => {
    const result = mapSyncFailure(makeIrLogging(), CTX);
    expect(result.source_record_model).toBe('ir.logging');
  });

  it('source_record_model is stock.picking for delivery_delay', () => {
    const result = mapDeliveryDelay(makeStockPicking(), CTX);
    expect(result.source_record_model).toBe('stock.picking');
  });

  it('source_record_model is account.move for invoice_overdue', () => {
    const result = mapInvoiceOverdue(makeAccountMove(), CTX);
    expect(result.source_record_model).toBe('account.move');
  });

  it('source_record_model is stock.inventory.line for stock_mismatch', () => {
    const result = mapStockMismatch(makeStockInventoryLine(), CTX);
    expect(result.source_record_model).toBe('stock.inventory.line');
  });

  it('source_event_type matches the connector event type', () => {
    expect(mapOrderCreated(makeSaleOrder(), CTX).source_event_type).toBe('order_created');
    expect(mapInventoryThreshold(makeStockQuant(), CTX).source_event_type).toBe('inventory_threshold');
    expect(mapSupplierDelay(makePurchaseOrder(), CTX).source_event_type).toBe('supplier_delay');
    expect(mapPaymentFailed(makeAccountMove(), CTX).source_event_type).toBe('payment_failed');
    expect(mapSyncFailure(makeIrLogging(), CTX).source_event_type).toBe('sync_failure');
    expect(mapDeliveryDelay(makeStockPicking(), CTX).source_event_type).toBe('delivery_delay');
    expect(mapInvoiceOverdue(makeAccountMove(), CTX).source_event_type).toBe('invoice_overdue');
    expect(mapStockMismatch(makeStockInventoryLine(), CTX).source_event_type).toBe('stock_mismatch');
  });

  it('source_record_id differs for different record ids', () => {
    const r1 = mapInventoryThreshold(makeStockQuant({ id: 771 }), CTX);
    const r2 = mapInventoryThreshold(makeStockQuant({ id: 772 }), CTX);
    expect(r1.source_record_id).not.toBe(r2.source_record_id);
  });

  it('source_idempotency_key is absent — owned by orqentra-ingest', () => {
    const result = mapOrderCreated(makeSaleOrder(), CTX);
    expect(result).not.toHaveProperty('source_idempotency_key');
  });
});

// ---------------------------------------------------------------------------
// organization_id isolation
// ---------------------------------------------------------------------------

describe('organization_id isolation', () => {
  it('propagates organization_id from context to all event types', () => {
    const ctx: MapperContext = { ...CTX, organization_id: 'org-enterprise-99' };
    const events = [
      mapOrderCreated(makeSaleOrder(), ctx),
      mapInventoryThreshold(makeStockQuant(), ctx),
      mapSupplierDelay(makePurchaseOrder(), ctx),
      mapPaymentFailed(makeAccountMove(), ctx),
      mapSyncFailure(makeIrLogging(), ctx),
      mapDeliveryDelay(makeStockPicking(), ctx),
      mapInvoiceOverdue(makeAccountMove(), ctx),
      mapStockMismatch(makeStockInventoryLine(), ctx),
    ];
    for (const evt of events) {
      expect(evt.organization_id).toBe('org-enterprise-99');
    }
  });
});

// ---------------------------------------------------------------------------
// Connector framework invariants
// ---------------------------------------------------------------------------

describe('connector framework invariants', () => {
  it('never sets final_severity (pipeline responsibility)', () => {
    const result = mapPaymentFailed(makeAccountMove(), CTX);
    expect(result).not.toHaveProperty('final_severity');
  });

  it('never sets anomaly_score (AI pipeline responsibility)', () => {
    const result = mapInventoryThreshold(makeStockQuant(), CTX);
    expect(result).not.toHaveProperty('anomaly_score');
  });

  it('never sets event_id (assigned by orqentra-ingest)', () => {
    const result = mapOrderCreated(makeSaleOrder(), CTX);
    expect(result).not.toHaveProperty('event_id');
  });

  it('source_category is always business_system for all Odoo events', () => {
    const events = [
      mapOrderCreated(makeSaleOrder(), CTX),
      mapInventoryThreshold(makeStockQuant(), CTX),
      mapSupplierDelay(makePurchaseOrder(), CTX),
      mapPaymentFailed(makeAccountMove(), CTX),
      mapSyncFailure(makeIrLogging(), CTX),
      mapDeliveryDelay(makeStockPicking(), CTX),
      mapInvoiceOverdue(makeAccountMove(), CTX),
      mapStockMismatch(makeStockInventoryLine(), CTX),
    ];
    for (const evt of events) {
      expect(evt.source_category).toBe('business_system');
    }
  });

  it('source_system is always odoo', () => {
    const result = mapOrderCreated(makeSaleOrder(), CTX);
    expect(result.source_system).toBe('odoo');
  });
});

// ---------------------------------------------------------------------------
// mapToRawEvent dispatch
// ---------------------------------------------------------------------------

describe('mapToRawEvent dispatch', () => {
  it('routes order_created correctly', () => {
    const result = mapToRawEvent({ eventType: 'order_created', record: makeSaleOrder() }, CTX);
    expect(result.subcategory).toBe('order_created');
  });

  it('routes inventory_threshold correctly', () => {
    const result = mapToRawEvent({ eventType: 'inventory_threshold', record: makeStockQuant() }, CTX);
    expect(result.subcategory).toBe('inventory_threshold');
  });

  it('routes supplier_delay correctly', () => {
    const result = mapToRawEvent({ eventType: 'supplier_delay', record: makePurchaseOrder() }, CTX);
    expect(result.subcategory).toBe('supplier_delay');
  });

  it('routes payment_failed correctly', () => {
    const result = mapToRawEvent({ eventType: 'payment_failed', record: makeAccountMove() }, CTX);
    expect(result.subcategory).toBe('payment_failure');
  });

  it('routes sync_failure correctly', () => {
    const result = mapToRawEvent({ eventType: 'sync_failure', record: makeIrLogging() }, CTX);
    expect(result.subcategory).toBe('sync_failure');
  });

  it('routes delivery_delay correctly', () => {
    const result = mapToRawEvent({ eventType: 'delivery_delay', record: makeStockPicking() }, CTX);
    expect(result.subcategory).toBe('delivery_delay');
  });

  it('routes invoice_overdue correctly', () => {
    const result = mapToRawEvent({ eventType: 'invoice_overdue', record: makeAccountMove() }, CTX);
    expect(result.subcategory).toBe('invoice_overdue');
  });

  it('routes stock_mismatch correctly', () => {
    const result = mapToRawEvent({ eventType: 'stock_mismatch', record: makeStockInventoryLine() }, CTX);
    expect(result.subcategory).toBe('stock_mismatch');
  });
});

// ---------------------------------------------------------------------------
// Fixture-based integration tests
// ---------------------------------------------------------------------------

describe('fixture-based tests', () => {
  it('maps real sales order fixture without throwing', () => {
    expect(() => mapOrderCreated(salesOrderFixture as OdooSaleOrder, CTX)).not.toThrow();
  });

  it('maps real invoice fixture for invoice_overdue without throwing', () => {
    expect(() => mapInvoiceOverdue(invoiceFixture as OdooAccountMove, CTX)).not.toThrow();
  });

  it('maps real inventory quant fixture without throwing', () => {
    expect(() => mapInventoryThreshold(inventoryQuantFixture as OdooStockQuant, CTX)).not.toThrow();
  });

  it('maps real purchase order fixture without throwing', () => {
    expect(() => mapSupplierDelay(purchaseOrderFixture as OdooPurchaseOrder, CTX)).not.toThrow();
  });

  it('sales order fixture: amount_total is 45600', () => {
    const result = mapOrderCreated(salesOrderFixture as OdooSaleOrder, CTX);
    expect(result.payload.amount_total).toBe(45600);
  });

  it('inventory quant fixture: qty_on_hand is 3', () => {
    const result = mapInventoryThreshold(inventoryQuantFixture as OdooStockQuant, CTX);
    expect(result.payload.qty_on_hand).toBe(3);
  });

  it('purchase order fixture: delay_days is 12 → high severity', () => {
    const result = mapSupplierDelay(purchaseOrderFixture as OdooPurchaseOrder, CTX);
    expect(result.payload.delay_days).toBe(12);
    expect(result.preliminary_severity).toBe('high');
  });

  it('invoice fixture: overdue_days is 23 → warning severity', () => {
    const result = mapInvoiceOverdue(invoiceFixture as OdooAccountMove, CTX);
    expect(result.payload.overdue_days).toBe(23);
    expect(result.preliminary_severity).toBe('warning');
  });
});

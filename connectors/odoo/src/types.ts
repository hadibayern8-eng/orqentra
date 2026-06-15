/** Raw Odoo API response shapes. Unique fields stay in payload per connector framework rules. */

export interface OdooRef {
  id: number;
  name: string;
}

export interface OdooUomRef {
  id: number;
  name: string;
}

export interface OdooProductRef {
  id: number;
  name: string;
  uom_id: OdooUomRef;
}

/** Odoo sale.order — triggers order_created */
export interface OdooSaleOrder {
  id: number;
  name: string;
  state: 'draft' | 'sent' | 'sale' | 'done' | 'cancel';
  date_order: string;
  partner_id: OdooRef;
  team_id: OdooRef | null;
  user_id: OdooRef | null;
  warehouse_id: OdooRef;
  order_line: OdooSaleOrderLine[];
  amount_total: number;
  currency_id: OdooRef;
  note: string | null;
  company_id: OdooRef;
}

export interface OdooSaleOrderLine {
  id: number;
  product_id: OdooRef;
  product_uom_qty: number;
  price_unit: number;
  price_subtotal: number;
}

/** Odoo stock.quant — triggers inventory_threshold */
export interface OdooStockQuant {
  id: number;
  product_id: OdooProductRef;
  location_id: OdooRef;
  qty_on_hand: number;
  virtual_available: number;
  reserved_quantity: number;
  reorder_min_qty: number;
  write_date: string;
  company_id: OdooRef;
}

/** Odoo purchase.order — triggers supplier_delay */
export interface OdooPurchaseOrder {
  id: number;
  name: string;
  state: 'draft' | 'sent' | 'to approve' | 'purchase' | 'done' | 'cancel';
  partner_id: OdooRef;
  date_order: string;
  date_approve: string | null;
  date_planned: string;
  delay_days: number;
  picking_type_id: { id: number; name: string; warehouse_id: OdooRef };
  order_line: OdooPurchaseOrderLine[];
  amount_total: number;
  currency_id: OdooRef;
  company_id: OdooRef;
}

export interface OdooPurchaseOrderLine {
  id: number;
  product_id: OdooRef;
  product_qty: number;
  price_unit: number;
  price_subtotal: number;
}

/** Odoo account.move — triggers payment_failed and invoice_overdue */
export interface OdooAccountMove {
  id: number;
  name: string;
  move_type: 'out_invoice' | 'in_invoice' | 'out_refund' | 'in_refund';
  state: 'draft' | 'posted' | 'cancel';
  partner_id: OdooRef;
  invoice_date: string;
  invoice_date_due: string;
  journal_id: OdooRef;
  amount_total: number;
  amount_residual: number;
  currency_id: OdooRef;
  payment_state: 'not_paid' | 'in_payment' | 'paid' | 'partial' | 'reversed' | 'invoicing_legacy';
  narration: string | null;
  overdue_days: number;
  invoice_line_ids: number[];
  company_id: OdooRef;
}

/** Odoo ir.logging — triggers sync_failure */
export interface OdooIrLogging {
  id: number;
  name: string;
  level: 'DEBUG' | 'INFO' | 'WARNING' | 'ERROR' | 'CRITICAL';
  message: string;
  func: string;
  path: string;
  line: number;
  type: 'client' | 'server';
  create_date: string;
  dbname: string;
}

/** Odoo stock.picking — triggers delivery_delay */
export interface OdooStockPicking {
  id: number;
  name: string;
  state: 'draft' | 'waiting' | 'confirmed' | 'assigned' | 'done' | 'cancel';
  picking_type_id: OdooRef;
  picking_type_code: 'incoming' | 'outgoing' | 'internal';
  partner_id: OdooRef | null;
  origin: string | null;
  carrier_id: OdooRef | null;
  scheduled_date: string;
  date_done: string | null;
  delay_days: number;
  location_id: OdooRef;
  location_dest_id: OdooRef;
  company_id: OdooRef;
}

/** Odoo stock.inventory.line — triggers stock_mismatch */
export interface OdooStockInventoryLine {
  id: number;
  product_id: OdooProductRef;
  location_id: OdooRef;
  theoretical_qty: number;
  product_qty: number;
  difference_qty: number;
  state: 'draft' | 'in_progress' | 'done';
  date: string;
  company_id: OdooRef;
}

/** Union of all Odoo source records handled by this connector */
export type OdooSourceRecord =
  | OdooSaleOrder
  | OdooStockQuant
  | OdooPurchaseOrder
  | OdooAccountMove
  | OdooIrLogging
  | OdooStockPicking
  | OdooStockInventoryLine;

/** Event types produced by this connector */
export type OdooEventType =
  | 'order_created'
  | 'inventory_threshold'
  | 'supplier_delay'
  | 'payment_failed'
  | 'sync_failure'
  | 'delivery_delay'
  | 'invoice_overdue'
  | 'stock_mismatch';

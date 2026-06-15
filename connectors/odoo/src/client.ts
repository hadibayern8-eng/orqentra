/**
 * Odoo API client placeholder.
 *
 * Wraps Odoo XML-RPC / REST calls.
 * Credentials are passed per-call and must not be stored on the instance.
 *
 * Rules:
 * - Never write to databases.
 * - Never call AI services.
 * - Only read from Odoo; send results to orqentra-ingest.
 */

import type { OdooCredentials } from './auth';
import type {
  OdooSaleOrder,
  OdooStockQuant,
  OdooPurchaseOrder,
  OdooAccountMove,
  OdooIrLogging,
  OdooStockPicking,
  OdooStockInventoryLine,
} from './types';

export interface PollOptions {
  since?: string;
  limit?: number;
}

/**
 * Fetches new/updated sales orders since the last sync checkpoint.
 *
 * TODO: implement using Odoo REST /api/sale.order or XML-RPC execute_kw.
 */
export async function fetchSaleOrders(
  _creds: OdooCredentials,
  _opts: PollOptions,
): Promise<OdooSaleOrder[]> {
  throw new Error('fetchSaleOrders: not implemented');
}

/**
 * Fetches stock quants where qty_on_hand < reorder_min_qty.
 *
 * TODO: implement using Odoo REST /api/stock.quant with domain filter.
 */
export async function fetchInventoryBelowThreshold(
  _creds: OdooCredentials,
  _opts: PollOptions,
): Promise<OdooStockQuant[]> {
  throw new Error('fetchInventoryBelowThreshold: not implemented');
}

/**
 * Fetches purchase orders with date_planned in the past (overdue delivery).
 *
 * TODO: implement using Odoo REST /api/purchase.order with domain filter.
 */
export async function fetchDelayedPurchaseOrders(
  _creds: OdooCredentials,
  _opts: PollOptions,
): Promise<OdooPurchaseOrder[]> {
  throw new Error('fetchDelayedPurchaseOrders: not implemented');
}

/**
 * Fetches posted invoices with payment_state != paid and invoice_date_due in the past.
 *
 * TODO: implement using Odoo REST /api/account.move with domain filter.
 */
export async function fetchOverdueInvoices(
  _creds: OdooCredentials,
  _opts: PollOptions,
): Promise<OdooAccountMove[]> {
  throw new Error('fetchOverdueInvoices: not implemented');
}

/**
 * Fetches invoices that have payment processing failures.
 *
 * TODO: implement using Odoo REST /api/account.move filtered by payment_state = 'not_paid'
 * and narration field containing failure details.
 */
export async function fetchFailedPayments(
  _creds: OdooCredentials,
  _opts: PollOptions,
): Promise<OdooAccountMove[]> {
  throw new Error('fetchFailedPayments: not implemented');
}

/**
 * Fetches ERROR/CRITICAL log entries from ir.logging since last sync.
 *
 * TODO: implement using Odoo REST /api/ir.logging with domain filter.
 */
export async function fetchSyncFailureLogs(
  _creds: OdooCredentials,
  _opts: PollOptions,
): Promise<OdooIrLogging[]> {
  throw new Error('fetchSyncFailureLogs: not implemented');
}

/**
 * Fetches outgoing stock pickings not shipped by their scheduled_date.
 *
 * TODO: implement using Odoo REST /api/stock.picking with domain filter.
 */
export async function fetchDelayedDeliveries(
  _creds: OdooCredentials,
  _opts: PollOptions,
): Promise<OdooStockPicking[]> {
  throw new Error('fetchDelayedDeliveries: not implemented');
}

/**
 * Fetches inventory adjustment lines with non-zero difference_qty.
 *
 * TODO: implement using Odoo REST /api/stock.inventory.line with domain filter.
 */
export async function fetchStockMismatches(
  _creds: OdooCredentials,
  _opts: PollOptions,
): Promise<OdooStockInventoryLine[]> {
  throw new Error('fetchStockMismatches: not implemented');
}

/**
 * Validates reachability and API key without producing events.
 * Used for test_connection checks at connector registration.
 *
 * TODO: implement a lightweight authenticated call (e.g., /api/res.users/me).
 */
export async function testConnection(_creds: OdooCredentials): Promise<boolean> {
  throw new Error('testConnection: not implemented');
}

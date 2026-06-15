# connector: odoo

**Type:** ERP  
**Category:** `erp`  
**Transport:** Polling (every 5 minutes) + Webhook (real-time order/payment events where supported)  
**Auth:** Odoo XML-RPC or REST API — API key stored in Vault  
**Language:** TypeScript / NestJS

## Purpose

Connects Orqentra to Odoo ERP. Collects business truth data: sales orders, inventory, purchase orders, invoices, payments, deliveries, and manufacturing orders.

## Collected Event Types

| Event Type | Trigger |
|-----------|---------|
| `order_created` | New sales order placed |
| `inventory_threshold` | Stock level drops below configured minimum |
| `supplier_delay` | Purchase order delivery date exceeded |
| `payment_failed` | Customer payment processing error |
| `sync_failure` | Odoo lost connectivity to a downstream system |
| `delivery_delay` | Delivery order not shipped by committed date |
| `invoice_overdue` | Invoice payment date passed without receipt |
| `stock_mismatch` | Physical count diverges from system record |

## Framework Rules

- Credentials retrieved from Vault at runtime — never cached beyond the current request
- Publishes only to `orqentra.raw.events.*` — never to normalized, AI, or delivery topics
- Implements `test_connection` endpoint — validates credentials without producing events
- All events mapped to Universal Event Schema via `ues_mapping` in connector registration

## Status

Structure placeholder. Implementation begins at Build Step 7 per `/docs/02_BUILD_ORDER.md`.

# connector: oracle-erp

**Type:** ERP  
**Category:** `erp`  
**Transport:** Oracle REST Data Services polling; Oracle Integration Cloud webhooks where licensed  
**Auth:** Oracle IDCS OAuth 2.0 — stored in Vault  
**Language:** TypeScript / NestJS

## Purpose

Connects Orqentra to Oracle ERP Cloud (Fusion). Collects procurement events, financial events, inventory data, order management events, supplier data, workflow approvals, payment issues, and delivery/fulfillment risks.

## Collected Signals

- Order management: order status, fulfillment risk, delivery promises
- Procurement: purchase order lifecycle, supplier performance, approval delays
- Financials: invoice processing, payment events, cash flow signals
- Inventory: stock levels, replenishment signals, material availability

## Framework Rules

- Credentials retrieved from Vault at runtime
- Publishes only to `orqentra.raw.events.*`
- Implements `test_connection` endpoint

## Status

Structure placeholder. Implementation begins at Build Step 7 per `/docs/02_BUILD_ORDER.md`.

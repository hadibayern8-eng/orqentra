# connector: sap

**Type:** ERP  
**Category:** `erp`  
**Transport:** SAP OData API polling; IDocs/BAPIs for event-driven integration where available  
**Auth:** SAP Basic Auth or OAuth 2.0 (SAP BTP) — stored in Vault  
**Language:** TypeScript / NestJS

## Purpose

Connects Orqentra to SAP S/4HANA and SAP ECC. Collects sales orders, purchase orders, material movements, production orders, plant maintenance events, warehouse events, delivery blocks, supplier delays, and financial postings.

## Collected Signals

- Sales and distribution: order-to-cash cycle events
- Materials management: goods movements, purchase order status, supplier delays
- Production planning: production order status, plant maintenance tickets, quality events
- Finance: financial postings, payment blocks, approval workflows
- Warehouse management: delivery blocks, goods receipt/issue events

## Framework Rules

- Credentials retrieved from Vault at runtime
- Publishes only to `orqentra.raw.events.*`
- Implements `test_connection` endpoint
- SAP-specific fields carried in the `payload` object; UES envelope fields are fixed

## Status

Structure placeholder. Implementation begins at Build Step 7 per `/docs/02_BUILD_ORDER.md`.

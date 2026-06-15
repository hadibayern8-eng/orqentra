# connector: dynamics365

**Type:** ERP  
**Category:** `erp`  
**Transport:** Microsoft Graph API polling + Dataverse webhook subscriptions  
**Auth:** Azure AD OAuth 2.0 (client credentials flow) — stored in Vault  
**Language:** TypeScript / NestJS

## Purpose

Connects Orqentra to Microsoft Dynamics 365 (Business Central, Finance, Supply Chain). Collects sales data, finance events, inventory movements, customer data, supply chain events, and approval delays.

## Collected Signals

- Sales order creation, modification, cancellation
- Finance events: payment delays, invoice aging, approval blocks
- Inventory movements and warehouse events
- Supply chain: purchase order status, supplier delivery tracking
- Business Central sync failures and connectivity issues

## Framework Rules

- Credentials retrieved from Vault at runtime
- Publishes only to `orqentra.raw.events.*`
- Implements `test_connection` endpoint
- Handles Microsoft Graph API throttling with exponential backoff per retry policy

## Status

Structure placeholder. Implementation begins at Build Step 7 per `/docs/02_BUILD_ORDER.md`.

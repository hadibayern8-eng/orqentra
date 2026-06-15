# connector: exchange

**Type:** Email  
**Category:** `collaboration`  
**Transport:** Microsoft Graph API (Exchange Online) or EWS (on-premises Exchange)  
**Auth:** Azure AD OAuth 2.0 — stored in Vault  
**Language:** TypeScript / NestJS

## Purpose

Connects Orqentra to Microsoft Exchange (Online or on-premises). Functionally equivalent to the Gmail connector but for Exchange/Outlook environments.

## Collected Signals

- Inbox volume patterns and anomalies per mailbox category
- Response time deviations
- Support and escalation mailbox volume spikes
- Cross-organizational communication pattern changes

## Privacy Constraints

Same as Gmail connector — aggregate signal extraction only, never raw content storage.

## Framework Rules

- Credentials retrieved from Vault at runtime
- Publishes only to `orqentra.raw.events.*`
- Implements `test_connection` endpoint
- Supports both Exchange Online (Graph API) and on-premises Exchange (EWS) — transport mode declared at connector registration

## Status

Structure placeholder. Implementation begins at Build Step 8 per `/docs/02_BUILD_ORDER.md`.

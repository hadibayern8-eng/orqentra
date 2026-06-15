# connector: gmail

**Type:** Email  
**Category:** `collaboration`  
**Transport:** Gmail API (Google Workspace) — polling with push notification support  
**Auth:** Google OAuth 2.0 (service account or user delegation) — stored in Vault  
**Language:** TypeScript / NestJS

## Purpose

Connects Orqentra to Gmail / Google Workspace. Detects email volume patterns, response time anomalies, support inbox spikes, and sentiment indicators that signal operational stress.

## Collected Signals

- Inbox volume spikes (e.g., +340% support inbox volume following an incident)
- Response time degradation per sender/domain category
- Escalation email patterns (e.g., customer complaints)
- Unread volume anomalies for critical communication channels

## Privacy Constraints

- Subject lines and body content are analyzed for aggregate signal extraction only — individual email content is never stored
- Email-level analysis requires explicit org-level consent
- Only aggregate signals (volume, response time, pattern deviations) are published as events

## Framework Rules

- Credentials retrieved from Vault at runtime
- Publishes only to `orqentra.raw.events.*`
- Implements `test_connection` endpoint

## Status

Structure placeholder. Implementation begins at Build Step 8 per `/docs/02_BUILD_ORDER.md`.

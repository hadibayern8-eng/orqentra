# connector: teams

**Type:** Collaboration  
**Category:** `collaboration`  
**Transport:** Microsoft Graph API webhooks + polling  
**Auth:** Azure AD OAuth 2.0 (client credentials) — stored in Vault  
**Language:** TypeScript / NestJS

## Purpose

Connects Orqentra to Microsoft Teams. Detects communication patterns, meeting cancellations, attendance anomalies, and escalation signals across Teams channels and meetings.

## Collected Signals

- Teams channel message volume patterns
- Meeting cancellations and attendance drops
- After-hours activity anomalies
- Escalation signals in designated channels
- Cross-team communication pattern changes

## Privacy Constraints

Same as the Slack connector — raw message content is never stored. Employee-level monitoring requires explicit org consent and per-employee notification.

## Framework Rules

- Credentials retrieved from Vault at runtime
- Publishes only to `orqentra.raw.events.*`
- Implements `test_connection` endpoint
- Handles Microsoft Graph API throttling per retry policy

## Status

Structure placeholder. Implementation begins at Build Step 8 per `/docs/02_BUILD_ORDER.md`.

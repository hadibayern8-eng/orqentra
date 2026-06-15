# connector: slack

**Type:** Collaboration  
**Category:** `collaboration`  
**Transport:** Slack Event API webhooks (HMAC-signed)  
**Auth:** Slack OAuth 2.0 bot token — stored in Vault  
**Language:** TypeScript / NestJS

## Purpose

Connects Orqentra to Slack. Detects communication pattern changes, escalation signals, after-hours activity anomalies, and sentiment shifts that often precede or accompany operational incidents.

## Collected Signals

- Message volume patterns (spike or drop per channel)
- Escalation keywords in ops/incident channels
- After-hours activity anomalies
- Cross-channel message frequency changes
- Specific pattern: ops messages that precede SCADA/ERP incidents (correlatable)

## Privacy Constraints

- Message content is analyzed for signal extraction only — raw message text is never stored in Orqentra
- Employee-level communication monitoring requires explicit org-level consent and per-employee transparency notification (enforced at connector registration)
- Payloads in the UES `payload` field contain extracted signals, not raw message content

## Framework Rules

- HMAC webhook signature (`X-Slack-Signature`) validated on every inbound event
- Credentials retrieved from Vault at runtime
- Publishes only to `orqentra.raw.events.*`
- Implements `test_connection` endpoint

## Status

Structure placeholder. Implementation begins at Build Step 8 per `/docs/02_BUILD_ORDER.md`.

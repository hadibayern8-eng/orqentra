# connector: jira

**Type:** Collaboration / Workflow  
**Category:** `collaboration`  
**Transport:** Jira webhook (real-time) + REST API polling fallback  
**Auth:** Jira API token (Basic Auth) or OAuth 2.0 — stored in Vault  
**Language:** TypeScript / NestJS

## Purpose

Connects Orqentra to Jira. Collects ticket lifecycle events that signal operational risk: unassigned tickets, overdue items, sprint failures, workload imbalances, and P1 escalations.

## Collected Event Types

| Event Type | Trigger |
|-----------|---------|
| `ticket_created` | New issue or ticket created |
| `ticket_overdue` | Issue past due date without resolution |
| `ticket_unassigned` | Issue open and unassigned beyond configured threshold |
| `sprint_failure` | Sprint closed with incomplete committed items |
| `escalation` | Ticket priority escalated to P1/critical |
| `workload_imbalance` | Assignee has significantly more open tickets than team average |

## Framework Rules

- HMAC webhook signature validated on every inbound webhook
- Credentials retrieved from Vault at runtime
- Publishes only to `orqentra.raw.events.*`
- Implements `test_connection` endpoint

## Status

Structure placeholder. Implementation begins at Build Step 8 per `/docs/02_BUILD_ORDER.md`.

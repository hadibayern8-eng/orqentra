# web-dashboard

The Orqentra internal SaaS web application. This is the primary interface for all authenticated users — admins, executives, operations managers, analysts, and employees.

## Interfaces Served

| Interface | Primary Users |
|-----------|--------------|
| Overview (org health, top risks) | All roles |
| Live Dashboard (real-time event feed) | Analyst, Manager, Admin |
| Events (full search and detail) | Analyst, Manager, Admin |
| Incidents (assign, resolve, SLA tracking) | Manager, Admin, Executive |
| Correlations (RCA results, causal chain viewer) | Analyst, Manager, Admin |
| Forecasts (evidence-backed predictions) | Manager, Admin, Executive |
| Executive Console (natural language AI query) | Executive, Admin |
| Reports (incident PDF, SLA, compliance) | Manager, Admin, Executive |
| Knowledge Base (resolved incident search) | Analyst, Manager, Admin |
| Entities (canonical registry, merge proposals) | Analyst, Admin |
| Connectors (marketplace, setup wizard, sync logs) | Admin |
| Alerts (rules, escalation chains) | Manager, Admin |
| Users & Roles | Admin |
| Organization Settings | Admin |
| Security & Compliance (SSO, SCIM, GDPR) | Admin |
| Audit Logs | Admin, Executive |
| Usage & Billing | Admin |
| Developer Portal (API keys, SDK docs) | Admin |
| Super Admin Console (Orqentra internal only) | super_admin |

## Design Direction

- Enterprise Fluent-style design language — see `/docs/07_UI_UX_SPEC.md`
- Premium command-center experience; not consumer-style
- Shell layout: top bar + collapsible left sidebar + main canvas + right slide-in detail panel
- Color palette: Enterprise Blue `#3478F6`, Dark Navy `#0B1020`, Surface White `#FFFFFF`
- Desktop-first; responsive down to tablet; mobile operational tasks handled by the native app

## Tech Stack

> **Not yet implemented.** Technology selections will follow the master documentation and be confirmed before development begins.

- React + TypeScript
- Component library built on Radix UI primitives following Orqentra's design tokens
- Real-time event feed via WebSocket (`orqentra-realtime`)
- Executive Console via SSE streaming (`orqentra-api`)
- Authentication via JWT RS256 (15-min access tokens + HttpOnly refresh cookie)

## Status

Structure placeholder. Implementation begins at Build Step 14–15 per `/docs/02_BUILD_ORDER.md`.

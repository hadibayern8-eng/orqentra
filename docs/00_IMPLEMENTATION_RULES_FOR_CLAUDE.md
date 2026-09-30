# 00 — Implementation Rules for Claude

These rules govern every code change Claude makes to the Orqentra platform.

---

## Source of Truth

- **`/docs/Orqentra_Master_Documentation.md` is the source of truth** for architecture, services, connectors, APIs, database design, UX/UI direction, and enterprise build order.
- Read it before making any architecture decisions.
- Do not invent new services, database tables, or Kafka topics outside the approved inventory.

---

## Build Discipline

- Do not build the whole platform in one prompt.
- Work in small, reviewable steps.
- Before coding, produce a short implementation plan and wait for confirmation.
- Stop after each major stream and wait for review.
- Do not change architecture without approval.

---

## Architecture Rules

| Rule | Detail |
|------|--------|
| Single responsibility | Each service owns one domain. Never combine domains in one service. |
| Kafka first | Kafka is the default communication layer between services. Synchronous HTTP only when a response is required in the same request path. |
| Universal Event Schema | Every event must conform to `/contracts/universal-event-schema.json`. |
| Kafka headers | Every Kafka message must include the five envelope headers `schema_version`, `organization_id`, `request_id`, `service_name`, `produced_at` (`organization_id`, never `org_id`). `schema_version` is the Kafka envelope version `"1"`, distinct from the UES body version `"1.0.0"`; `service_name` is the service that published this record; `produced_at` is this publication's time. The five pipeline producers emit them, and each consumer stage — `orqentra-validate`, `orqentra-resolve`, `orqentra-classify` and `orqentra-enrich` — verifies all five headers (including the exact expected `service_name`) and header/body `organization_id` equality, refusing terminal defects to the canonical pipeline DLQ `orqentra.dlq.pipeline`. This is structural/envelope verification only: connector event-type **declaration** enforcement (rejecting an undeclared `_source_event_type`) is **not live yet**. See `/contracts/kafka-message-headers.md`. |
| Tenant isolation | Every tenant-facing operation must enforce `organization_id` at every database query. Never return data across org boundaries. |
| Connector framework | New data sources must be added through the connector framework. Never modify core AI, dashboard, storage, notification, or forecast layers for a new source. |
| Connectors publish only to `raw.events` | Connectors must never write to databases or call AI services directly. |

---

## Security Rules

| Rule | Detail |
|------|--------|
| No hardcoded secrets | Never hardcode credentials, API keys, tokens, tenant IDs, or passwords. |
| Vault for connector credentials | Connector credentials stored only as Vault path references — never in PostgreSQL or environment variables. |
| No credential logging | Never log credentials, tokens, refresh tokens, or sensitive payloads. |
| RBAC everywhere | Enforce role-based access control on every API endpoint. |
| Audit logging | Add audit log entries for all important user and system actions. |

---

## Testing Rules

- Every backend feature must include tests.
- Every API endpoint must include validation tests.
- Every connector must include mock-source tests.
- Do not mark work complete until tests pass.
- **Privilege-sensitive SQL must be proven against real PostgreSQL under the actual least-privilege runtime role.** Any security-sensitive behaviour involving `RETURNING`, `ON CONFLICT`, affected-row interpretation, `FOR UPDATE`, concurrency, RLS, tenant context, `SECURITY DEFINER` functions, triggers, or column-level grants requires a real PostgreSQL integration test run as the real restricted role. Mocks may supplement that proof but never replace it — a mock cannot model a privilege boundary or a driver's return shape, and both have already produced defects that passed review with a fully green suite. See **`docs/09_TESTING_RULES.md` → "Privilege-Sensitive SQL Must Be Proven Against Real PostgreSQL"** for the full rule, the triggering cases, and what the test must assert.

---

## UI Rules

- Internal SaaS UI must follow the enterprise Fluent-style direction in Section 20 of the master documentation.
- Build premium enterprise admin-console experience only. No consumer-style screens.
- Marketing website must use Orqentra identity. Do not copy Microsoft text or layout directly.

---

## Database Write Order

When writing across multiple databases in a single operation, always follow this order:

1. **Kafka first** — delivery guarantee before any database write
2. **ClickHouse second** — primary event store
3. **Neo4j/AGE third** — graph enrichment (references event_ids that must exist in ClickHouse)
4. **Pinecone fourth** — semantic index (rebuildable if missing)
5. **PostgreSQL fifth** — operational metadata
6. **Redis last** — always derived from confirmed durable data

---

## Forbidden Actions

- Do not `git push --force` to any shared branch without confirmation
- Do not delete migrations or schema history files
- Do not commit secrets, credentials, `.env` files, or Vault tokens
- Do not bypass linting or test hooks (`--no-verify`)
- Do not add `console.log` with sensitive data to any file

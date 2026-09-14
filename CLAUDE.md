# Orqentra Claude Instructions

## Source of Truth

* Read `/docs/Orqentra_Master_Documentation.md` before making architecture decisions.
* The master documentation is the source of truth for architecture, services, connectors, APIs, database design, UX/UI direction, and enterprise build order.
* Follow Section 19: Enterprise Build Execution Plan.
* Follow Section 20 for UX/UI and product experience direction.

## Build Discipline

* Do not build the whole platform in one prompt.
* Work in small, reviewable steps.
* Before coding, produce a short implementation plan.
* Stop after each major stream and wait for review.
* Do not invent new services outside the approved service inventory.
* Do not change architecture without approval.

## Architecture Rules

* Every service must remain single-responsibility.
* Kafka is the default communication layer between services.
* Every event must follow the Universal Event Schema.
* Every Kafka message must include required headers such as `schema_version`, `organization_id`, and `request_id`.
* Every tenant-facing operation must enforce `organization_id` isolation.
* New data sources must be added through the connector framework, not by modifying core AI, dashboard, storage, notification, or forecast layers.
* Connectors must submit raw connector events through the approved `orqentra-ingest` boundary and must never publish to Kafka directly — `orqentra-ingest` owns publication to the raw-event topic.
* Downstream normalization (validate, resolve, classify, enrich) produces the final Universal Event — a connector never assembles one itself.
* Connectors must not write directly to databases or call AI services.

## Security Rules

* Never hardcode secrets, credentials, tenant IDs, API keys, tokens, or passwords.
* Connector credentials must be stored only as Vault references.
* Do not log credentials, tokens, or sensitive payloads.
* Enforce RBAC and tenant isolation in all APIs.
* Add audit logging for important user and system actions.

## Testing Rules

* Every backend feature must include tests.
* Every API endpoint must include validation tests.
* Every connector must include mock-source tests.
* Do not mark work complete until tests pass.

## UI Rules

* Internal SaaS UI must follow the enterprise Fluent-style direction in the master documentation.
* Build a premium enterprise admin-console experience.
* Do not create consumer-style screens.
* Marketing website must use Orqentra identity and not copy Microsoft text or layout directly.

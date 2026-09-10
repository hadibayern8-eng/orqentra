# 03 — Backend Rules

Engineering rules for all Orqentra backend services (TypeScript/NestJS and C#/.NET 8).

---

## Service Design Rules

| Rule | Detail |
|------|--------|
| Single responsibility | Every service owns one domain and one domain only. `orqentra-store` writes to ClickHouse. `orqentra-correlate` does RCA. Never both in one service. |
| Stateless services | All service state lives in databases. Pods can be replaced or scaled horizontally without data loss. |
| Fail fast | Services crash on unrecoverable errors. Kubernetes restarts them. Kafka retains messages — no events are lost during restarts. |
| Independent deployability | Each service has its own Docker image, deployment spec, and release cycle. Services share no code except via the `/packages` libraries. |
| Observable by default | Every service emits structured JSON logs (pino / Serilog), Prometheus metrics on `:9090/metrics`, and OpenTelemetry traces. |

---

## Communication Rules

| Pattern | When to Use |
|---------|-------------|
| Kafka (async) | Default. All event flow, AI results, notifications. |
| HTTP (sync) | Gateway → orqentra-api and orqentra-iam only — when a response is required in the same request path. |
| Redis Pub/Sub | orqentra-realtime pushing to WebSocket clients. |
| gRPC (mTLS) | Native Agent → orqentra-ingest for high-throughput infrastructure events only. |

Services discover each other via Kubernetes DNS. URLs are never hardcoded.

---

## Kafka Rules

- Every Kafka message must include: `schema_version`, `organization_id`, `request_id`, `service_name`, `produced_at`. See `/contracts/kafka-message-headers.md`.
- All producers use idempotent mode.
- Kafka offsets are committed **only after** successful downstream processing — never pre-commit.
- Dead-letter queue (DLQ) used for messages that fail after max retries.
- Consumers scale on Kafka consumer lag via HPA.

---

## Database Rules

### Write Order

When a single operation touches multiple databases, always follow this order:
1. Kafka — delivery guarantee before any database write
2. ClickHouse — primary event store confirmed
3. Neo4j/AGE — graph enrichment (references event_ids that must exist)
4. Pinecone — semantic index (rebuildable if missing)
5. PostgreSQL — operational metadata
6. Redis — always derived from confirmed durable data

### Query Rules

- Every database query on tenant data must include `WHERE organization_id = $org_id`.
- PostgreSQL: Row-Level Security (RLS) policies enforced per tenant.
- ClickHouse: Per-org users with row policies.
- Redis: All keys namespaced as `orqentra:{domain}:{org_id}:{key}`.
- Neo4j/AGE: All graph queries scoped to org namespace.
- Pinecone: All queries filtered by `organization_id` metadata.

### No Direct DB-to-DB Communication

Databases never talk to each other directly. Only services communicate with databases.

---

## API Response Rules

- All REST responses use the standard envelope — see `/contracts/standard-api-response.json`.
- All errors use machine-readable codes from `/contracts/error-codes.md`.
- All timestamps are ISO 8601 UTC.
- All IDs are UUID v4 lowercase with hyphens.
- All list endpoints use cursor-based pagination.
- All POST requests accept `Idempotency-Key` header.

---

## Configuration Rules

- All configuration loaded from environment variables.
- Environment variables validated at startup with zod (TypeScript) or `IOptions<T>` (C#) — service fails to start if required config is missing.
- Never hardcode: service URLs, database connection strings, API keys, tenant IDs.
- Kubernetes DNS for service discovery: `http://orqentra-iam.orqentra-prod.svc.cluster.local`.

---

## Logging Rules

- All logs are structured JSON (pino for TypeScript, Serilog for .NET).
- Every log line includes: `timestamp`, `level`, `service`, `request_id`, `organization_id`.
- Never log: credentials, tokens, refresh tokens, Vault secrets, raw event payloads containing PII.
- Log levels: `error`, `warn`, `info`, `debug` — never `trace` in production.

---

## Error Handling Rules

- Use typed error classes — never `throw new Error("string")` for domain errors.
- Unhandled promise rejections crash the process — Kubernetes will restart.
- Kafka consumer errors write to DLQ after max retries — never silently discard.
- HTTP errors always include the machine-readable `code` from `error-codes.md`.

---

## TypeScript-Specific Rules

- Strict TypeScript — `strict: true` in all `tsconfig.json` files.
- No `any` — use `unknown` and type guards.
- No `!` non-null assertions without a comment explaining the invariant.
- Shared types come from `/packages/shared-types` — never redefine in service code.

---

## C# / .NET-Specific Rules

- `#nullable enable` in all `.cs` files.
- No `dynamic` type.
- Use `Dapper` for ClickHouse/PostgreSQL queries — no raw string SQL without parameter binding.
- `MassTransit` with Kafka transport for all Kafka consumer/producer patterns.

---

## Connector Runtime Verification Rules

| Rule | Detail |
|------|--------|
| One writer for ordinary verification | `verified_configuration_revision` may be written for an ordinary runtime test ONLY by the generic Test Connection orchestration layer. Source adapters, source services and connection testers must not call the verification compare-and-set. The separately Manage-gated legacy activation path is the one other permitted caller. |
| Certify only what was tested | The epoch and schema version passed to the compare-and-set must be captured BEFORE the external call, from the same resolution that produced the tested configuration. Never read the connector after a successful test and certify what is current. |
| A rejected verification is discarded | Stale, secret-mutation-in-progress and not-found all mean nothing was certified. No retry, no re-read, no second compare-and-set on any path. |
| Audit is owned by the framework | The mandatory request/outcome audit pair for an audited generic operation is a constructor dependency of the orchestrating layer, never something each connector author wires. |

### Audit ordering and cancellation

- A `*_requested` audit is written BEFORE any side effect and **fails closed**. It may honour the request cancellation token, because nothing has happened yet.
- A `*_completed` audit is **best effort** and must never replace the caller's result or exception.
- **Once a fail-closed requested audit has succeeded and side effects may have occurred, the best-effort completion attempt must NOT be suppressed because the originating HTTP request token was cancelled.** A client that disconnects mid-operation is precisely the case where the trail must not be empty. Use a token independent of the request and rely on the driver's bounded connection/command timeouts; do not start background work.

**Existing debt:** the connector-configuration, secret-recovery and backfill audit writers predate this cancellation rule and pass the request token to their completion writes. They are not yet compliant, and that is recorded rather than hidden.

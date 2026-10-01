# orqentra-ingest

**Layer:** Ingestion  
**Language:** TypeScript / NestJS

## Responsibility

The ingest boundary. Accepts raw connector events from `orqentra-api`'s connector raw-event
dispatcher, authenticates the caller's IAM service token, binds the event to a connector of the
token's organization, stamps `event_id`, `source_idempotency_key`, `processing_time` and
`arrival_lag_sec`, and publishes to `orqentra.raw.events.<source_category>`. It does not validate
event types, normalize, resolve or enrich — the pipeline downstream does that. It writes nothing to
PostgreSQL.

## HTTP surface

| Route | Auth | Purpose |
|---|---|---|
| `POST /v1/events` | IAM service token (`Authorization: Bearer`) | Accept one raw connector event |
| `GET /health` | anonymous | Liveness |
| `GET /health/ready` | anonymous | Readiness (Kafka producer connected) |

`POST /v1/events`, in order (Item 12):

1. **Authentication** — the service token is verified (RS256, exact issuer, audience
   `orqentra-ingest`, `token_use` `service`, scope `events:publish`, zero clock tolerance). Every
   authentication failure is one generic `401 Unauthorized` + `WWW-Authenticate: Bearer`, checked
   before the body.
2. **Validation** — the DTO rules; failures (including a malformed `connector_id`) are `400`.
3. **Connector binding** — the body's `organization_id` must equal the token's organization (the token
   is the only tenant authority); the connector must exist in that organization, be enabled and have
   the same `source_system`. Refusals are a generic `403 Forbidden` (a foreign connector answers like a
   missing one). The read runs under transaction-local RLS as the direct-login `orqentra_ingest` role;
   if that database is unavailable the answer is `503`.
4. **Event-type fence (Runtime Event-Type H1c-F4 — committed source, NOT DEPLOYED)** — only for a successful
   binding: exactly one `X-Orqentra-Event-Type-Fence` header (canonical positive BIGINT decimal) must equal the
   connector's current `event_type_fence_generation`, read in the same binding statement. A missing, repeated,
   malformed, stale or future fence is one fixed `409` (`event_type_fence_rejected`), and nothing is published. 409 on
   this route means nothing else.
5. **Publish** — to Kafka with the binding's identity, plus the raw header `event_type_fence_generation` (the verified
   generation). Exactly `202 Accepted`
   (`event_id`, `source_idempotency_key`) is the only acknowledgement; an internal invariant or Kafka failure after a successful binding is `500`.

The full status contract is in `docs/05_API_SPEC.md`.

## Configuration

Required — the process refuses to start without them (`src/config/ingest-env.ts`); refusals name the
variable, never its value:

| Variable | Meaning |
|---|---|
| `JWT_PUBLIC_KEY` | IAM's RS256 **public** key (PEM, ≥ 2048-bit RSA; `\n`-escaped newlines accepted) |
| `JWT_ISSUER` | IAM's issuer, compared exactly |
| `POSTGRES_HOST` / `POSTGRES_PORT` / `POSTGRES_DB` | The connector-binding database |
| `POSTGRES_USER` | Must be exactly `orqentra_ingest` |
| `POSTGRES_PASSWORD` | The `orqentra_ingest` password — never stored in a tracked file |

Optional: `PORT` (default `3001`), `LOG_LEVEL` (default `info`), `KAFKA_BROKERS`, `KAFKA_CLIENT_ID`,
`KAFKA_RAW_EVENTS_TOPIC_PREFIX` (default `orqentra.raw.events`). See `.env.example`.

**Fail-closed startup.** Before the application is created, `src/bootstrap.ts` validates the
configuration and asks PostgreSQL itself to confirm the approved posture of the login: `session_user`
and `current_user` are `orqentra_ingest`; LOGIN, NOSUPERUSER, NOBYPASSRLS, NOINHERIT, NOCREATEDB,
NOCREATEROLE, NOREPLICATION; no memberships; owns nothing; `SELECT` on `connectors` and no write on
it. Any failure stops the process.

There is **no auth-bypass or optional-authentication mode**, and no unauthenticated composition of
the application.

## Running locally

The ingest container is created with its authenticated configuration by
`.\scripts\ingest-runtime.ps1 -Action activate` (applies `infra/docker/docker-compose.ingest-auth.yml`
and injects the public key, issuer and the DPAPI-held database password); `-Action status` shows what
it is running. IAM and `orqentra-api` are started with `.\scripts\start-local-dev.ps1`. An anonymous
`POST /v1/events` is refused with `401`. See `docs/integration/LOCAL_PIPELINE_TEST.md`.

## References

- Security rules (service token, `orqentra_ingest` role, binding): `docs/08_SECURITY_RULES.md`
- Item 12 closeout and connector dispatch: `docs/06_CONNECTOR_FRAMEWORK.md`

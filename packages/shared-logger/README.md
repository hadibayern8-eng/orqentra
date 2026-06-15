# shared-logger

Shared structured logging library for all TypeScript/NestJS services.

## Contents (planned)

- Pino-based structured JSON logger
- Automatic `organization_id`, `request_id`, and `service_name` injection from context
- Log level configuration from environment
- Redaction rules — credentials, tokens, and sensitive payload fields are never logged
- CloudWatch / Loki transport configuration

## Logging Rules

- All logs are structured JSON
- Log levels: `error`, `warn`, `info`, `debug` — never `trace` in production
- Never log: credentials, tokens, refresh tokens, Vault secrets, raw event payloads containing PII
- Every log line includes: `timestamp`, `level`, `service`, `request_id`, `organization_id` (where available)

## Status

Structure placeholder.

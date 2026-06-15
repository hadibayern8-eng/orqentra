# shared-config

Shared configuration utilities for all Orqentra services.

## Contents (planned)

- Environment variable loading and validation (using `zod` schemas)
- Kafka topic name constants and builders
- Redis key namespace builders (e.g., `buildHealthKey(orgId)`)
- Service URL resolvers (Kubernetes DNS — never hardcoded)
- Log level configuration
- OpenTelemetry setup helpers

## Rules

- Never hardcode secrets, credentials, API keys, tenant IDs, or environment-specific URLs
- All config loaded from environment variables validated at startup
- Service discovery via Kubernetes DNS only

## Status

Structure placeholder.

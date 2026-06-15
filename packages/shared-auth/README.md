# shared-auth

Shared authentication and authorization utilities for all TypeScript/NestJS services.

## Contents (planned)

- JWT RS256 validation middleware (verifies tokens issued by `orqentra-iam`)
- `organization_id` extraction from verified JWT claims
- NestJS guards: `JwtAuthGuard`, `RolesGuard`, `OrgIsolationGuard`
- Machine token validation
- gRPC mTLS certificate validation helpers (for Native Agent)
- Role hierarchy utilities: `canAccess(role, resource, action)`

## Rules

- Never validates or issues tokens — that is exclusively `orqentra-iam`'s responsibility
- All services use this package to verify tokens, never to issue them
- `OrgIsolationGuard` must be applied to every tenant-facing endpoint

## Status

Structure placeholder.

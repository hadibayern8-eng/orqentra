# shared-types

Shared TypeScript type definitions used across all TypeScript/NestJS services and the web dashboard.

## Contents (planned)

- `OrqentraEvent` — the Universal Event Schema TypeScript interface
- `KafkaMessageHeaders` — required Kafka message header types
- `StandardApiResponse<T>` — standard REST response envelope
- `ConnectorContract` — connector registration type
- `EntityCanonical`, `EntityAlias` — entity registry types
- Role enums: `UserRole`, `OrgTier`, `EventCategory`, `EventSeverity`
- All shared enums from the master schema

## Rules

- No runtime logic — types and interfaces only
- No circular dependencies with other packages
- Exported as a plain TypeScript package (not compiled to JS separately — consumed as source)

## Status

Structure placeholder.

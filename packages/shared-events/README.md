# shared-events

Shared Kafka event utilities for all TypeScript/NestJS services.

## Contents (planned)

- KafkaJS producer factory with idempotent producer configuration
- KafkaJS consumer factory with consumer group configuration
- Required Kafka message header builder: `schema_version`, `organization_id`, `request_id`
- Topic name registry (imported from `shared-config`)
- Dead-letter queue (DLQ) publisher helper
- Message serialization/deserialization with schema validation

## Kafka Message Header Requirements

Every Kafka message produced by any Orqentra service must include:

```typescript
{
  schema_version: string;    // Kafka envelope version: "1" (the UES body uses "1.0.0" separately)
  organization_id: string;   // org_xxx — tenant isolation
  request_id: string;        // UUID — traces through all services
  service_name: string;      // producing service name
  produced_at: string;       // ISO 8601 UTC timestamp
}
```

## Rules

- All Kafka producers use idempotent mode
- Kafka offsets committed only after successful downstream processing
- DLQ topic used for messages that fail processing after max retries

## Status

Structure placeholder.

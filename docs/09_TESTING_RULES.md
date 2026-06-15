# 09 — Testing Rules

Testing requirements for all Orqentra services, APIs, and connectors.

---

## Non-Negotiable Rules

| Rule | Detail |
|------|--------|
| Every backend feature must have tests | No feature is marked complete without passing tests |
| Every API endpoint must have validation tests | Every endpoint tested for: valid request success, invalid input rejection, missing auth rejection, wrong role rejection, org isolation (no cross-tenant data leakage) |
| Every connector must have mock-source tests | Every connector tested against a mock source server — real external systems are never required in CI |
| Tests must pass before marking work done | Do not declare a task complete if any test is failing |

---

## Test Categories

### Unit Tests

- Test individual functions, classes, and utilities in isolation
- No external dependencies (database, Kafka, Redis, HTTP) — all mocked
- Fast — must run in < 5 seconds total per service
- Coverage: business logic, rule engine, UES mapping, entity matching algorithms

### Integration Tests

- Test a service's interaction with its real dependencies
- Use Docker Compose to spin up real instances: Kafka, PostgreSQL, Redis, ClickHouse
- Do not mock databases — integration tests must hit real databases
- Test: Kafka message consumption, database writes, cache interactions

### End-to-End Tests (Pipeline)

- Test the full normalization pipeline: raw event → `normalized.events`
- Run against a local Docker Compose stack with all pipeline services
- Verify the complete event transformation through all four normalization stages

### API Tests

- Every REST endpoint tested with the standard response envelope shape
- Tests for: authentication (valid token, expired token, missing token), authorization (correct role, wrong role, different org), input validation (required fields, format validation, enum validation), pagination behavior, idempotency key behavior

### Connector Tests

- Every connector tested with a mock server that simulates the source system
- Tests for: successful poll/webhook, rate limit handling, auth failure, retry behavior, malformed response handling, event type contract compliance
- Never call real external APIs in CI

---

## Test File Location Convention

```
/services/orqentra-ingest/
  src/
    ingest.service.ts
  test/
    unit/
      ingest.service.spec.ts
    integration/
      ingest.integration.spec.ts

/connectors/odoo/
  src/
    odoo.connector.ts
  test/
    odoo.connector.spec.ts          (unit)
    odoo.mock-server.spec.ts        (integration with mock Odoo server)
```

---

## Kafka Consumer Testing

- Use `kafkajs` test helpers or in-memory Kafka for unit tests
- Use a real Kafka broker (Docker) for integration tests
- Test: message deserialization, header validation (`organization_id`, `schema_version`), DLQ routing on failure, offset commit only after confirmed processing

---

## Tenant Isolation Testing (Required for Every Service)

Every service with tenant-scoped data must have a test that proves isolation:

```typescript
it('should not return data from a different organization', async () => {
  const orgA = await createTestOrg();
  const orgB = await createTestOrg();

  await createEvent(orgA.id, { ... });

  const result = await getEvents(orgB.id);
  expect(result).toHaveLength(0);
});
```

---

## Load Testing (Build Step 27)

Load testing is required before Enterprise Release 1.0.

| Target | Tool | Acceptance Criteria |
|--------|------|-------------------|
| Normalization pipeline | k6 or Gatling | P95 source-to-dashboard latency < 400ms at 1,000 events/sec |
| RCA generation | k6 | P95 < 5 seconds at 50 concurrent RCA triggers |
| API read endpoints | k6 | P95 < 100ms for cached endpoints, < 500ms for uncached |
| WebSocket connections | k6 | 10,000 concurrent connections without message loss |

---

## Test Environment Rules

- CI runs against Docker Compose — no mocks for infrastructure
- Secrets in CI use environment variables — never committed to repo
- Tests are deterministic — no random data without seeded randomness
- Test databases are isolated per test run — no shared state between test suites
- All test data created in tests is cleaned up after the test (or uses transactions that are rolled back)

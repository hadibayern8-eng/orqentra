# orqentra-provision

**Layer:** Delivery  
**Language:** TypeScript / NestJS  
**Replicas:** 2

## Responsibility

Orchestrates all tenant lifecycle events: onboarding, plan upgrades, and GDPR deletion. Uses the saga pattern with compensation — if any provisioning step fails, all prior steps are reversed.

## Lifecycle Operations

### Tenant Onboarding

1. Create org record in PostgreSQL (`organizations`, `tenant_plans`, `org_quotas`)
2. Create per-org ClickHouse user with row policy
3. Initialize Neo4j/AGE graph namespace
4. Create Kafka topics (shared or dedicated per tier)
5. Seed Redis routing config

### Plan Upgrade (Growth → Enterprise)

1. Update `tenant_plans` + `org_quotas` in PostgreSQL
2. Provision dedicated Neo4j AuraDB
3. Migrate AGE graph (dual-write period)
4. Update `graph_engine` column to `neo4j`
5. Provision dedicated Kafka topics
6. Create dedicated ClickHouse namespace
7. Increase Redis memory budget
8. Drop AGE graph after 30-day rollback window

### GDPR Deletion (72-hour SLA)

1. PostgreSQL — `DELETE WHERE organization_id = $org`
2. ClickHouse — `DROP PARTITION` per-org per-month
3. Neo4j/AGE — `DETACH DELETE` all nodes for org
4. Redis — `SCAN + DEL` all `orqentra:*:{org_id}:*` keys
5. Pinecone — `deleteMany` by `organization_id` filter
6. S3 — `aws s3 rm` prefix recursive
7. Kafka — log compaction removes org records within retention window

Audit trail of the deletion operation itself is retained.

## Saga Compensation

Every step registers a compensation action. On failure, all completed steps are compensated in reverse order. The saga state is persisted in PostgreSQL to survive pod restarts.

## Primary Dependencies

- PostgreSQL (org lifecycle state, saga state)
- ClickHouse (tenant provisioning, GDPR deletion)
- Kafka (topic provisioning)
- Redis (routing config seed, GDPR key deletion)
- Neo4j / AGE (graph namespace)
- Pinecone (namespace deletion)
- S3 (GDPR data deletion)

## Status

Structure placeholder. Implementation begins at Build Step 3 (onboarding skeleton) and matures through the build plan per `/docs/02_BUILD_ORDER.md`.

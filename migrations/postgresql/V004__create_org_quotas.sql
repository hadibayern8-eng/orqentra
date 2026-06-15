-- V004: Per-org enforced resource limits.
-- Mirrors the plan defaults at org creation time; can be overridden per org for custom contracts.
-- Drives all routing decisions: ingestion throttle, ClickHouse concurrency, Redis budget.
-- 0 in a limit column means "unlimited".

CREATE TABLE org_quotas (
  id                        UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
  organization_id           UUID        NOT NULL UNIQUE REFERENCES organizations(id),
  plan_id                   UUID        NOT NULL REFERENCES tenant_plans(id),
  max_events_per_day        BIGINT      NOT NULL,
  max_concurrent_ch_queries INTEGER     NOT NULL,  -- 0 = unlimited
  kafka_byte_rate_bps       BIGINT      NOT NULL,  -- 0 = unlimited
  redis_quota_mb            INTEGER     NOT NULL,
  hot_retention_days        INTEGER     NOT NULL,
  pinecone_vector_limit     INTEGER     NULL,       -- NULL = unlimited
  api_rate_limit_per_min    INTEGER     NOT NULL DEFAULT 1000,
  created_at                TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  updated_at                TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_org_quotas_organization_id ON org_quotas (organization_id);
CREATE INDEX idx_org_quotas_plan_id         ON org_quotas (plan_id);

CREATE TRIGGER set_updated_at
  BEFORE UPDATE ON org_quotas
  FOR EACH ROW EXECUTE FUNCTION trigger_set_updated_at();

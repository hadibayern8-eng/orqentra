-- V002: Tenant plan definitions — tier limits, routing config, and feature flags.
-- Seeded in V015. Referenced by organizations and org_quotas.
-- 0 in a limit column means "unlimited" (Enterprise tier).

CREATE TABLE tenant_plans (
  id                       UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
  plan_code                TEXT        NOT NULL UNIQUE,  -- stable lookup key: starter | growth | enterprise
  name                     TEXT        NOT NULL UNIQUE,  -- display name: Starter | Growth | Enterprise
  max_events_per_day       BIGINT      NOT NULL,
  max_concurrent_ch_queries INTEGER    NOT NULL,    -- 0 = unlimited
  graph_engine             TEXT        NOT NULL CHECK (graph_engine IN ('age', 'neo4j')),
  embedding_policy         TEXT        NOT NULL CHECK (embedding_policy IN ('selective', 'full')),
  kafka_mode               TEXT        NOT NULL CHECK (kafka_mode IN ('shared', 'dedicated')),
  kafka_byte_rate_bps      BIGINT      NOT NULL,    -- 0 = unlimited
  redis_quota_mb           INTEGER     NOT NULL,
  hot_retention_days       INTEGER     NOT NULL,
  created_at               TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  updated_at               TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TRIGGER set_updated_at
  BEFORE UPDATE ON tenant_plans
  FOR EACH ROW EXECUTE FUNCTION trigger_set_updated_at();

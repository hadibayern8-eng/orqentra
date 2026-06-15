-- V015: Seed the three standard tenant plans.
-- 0 in a numeric limit column means "unlimited" (Enterprise tier).
-- kafka_byte_rate_bps: Starter = 1 MB/s, Growth = 10 MB/s, Enterprise = unlimited.
-- These rows are referenced by org_quotas at tenant onboarding time.

INSERT INTO tenant_plans (
  plan_code,
  name,
  max_events_per_day,
  max_concurrent_ch_queries,
  graph_engine,
  embedding_policy,
  kafka_mode,
  kafka_byte_rate_bps,
  redis_quota_mb,
  hot_retention_days
) VALUES
  (
    'starter',
    'Starter',
    100000,
    2,
    'age',
    'selective',
    'shared',
    1048576,    -- 1 MB/s
    512,
    30
  ),
  (
    'growth',
    'Growth',
    2000000,
    10,
    'age',
    'selective',
    'shared',
    10485760,   -- 10 MB/s
    2048,
    90
  ),
  (
    'enterprise',
    'Enterprise',
    0,          -- unlimited
    0,          -- unlimited
    'neo4j',
    'full',
    'dedicated',
    0,          -- unlimited
    8192,
    365
  );

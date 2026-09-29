-- =============================================================================
-- ClickHouse initialization — orqentra.events table
-- This is the central event store. All normalized events land here.
-- ReplacingMergeTree(processing_time) keyed by the ORDER BY tuple
-- (organization_id, category, event_time, event_id): a re-processed event with the SAME
-- event_id converges to one row on merge, and reads using FINAL see one row. It does NOT
-- deduplicate on source_idempotency_key, and it is not exactly-once: until a merge, a
-- query without FINAL can see a replayed copy.
--
-- Production: 4-tier storage policy (hot SSD → warm HDD → cold S3 → archive S3 Glacier)
--             TTL MOVE rules reference named volumes defined in storage_configuration.
-- Local dev:  single default disk — only the DELETE TTL rule is active.
-- =============================================================================

CREATE DATABASE IF NOT EXISTS orqentra;

CREATE TABLE IF NOT EXISTS orqentra.events
(
    -- Identity
    event_id                UUID,
    correlation_id          Nullable(UUID),
    source_idempotency_key  String,
    organization_id         String,

    -- Timing
    event_time              DateTime64(3, 'UTC'),
    processing_time         DateTime64(3, 'UTC'),
    ingestion_time          DateTime64(3, 'UTC') DEFAULT now64(),

    -- Source
    source_system           LowCardinality(String),
    source_category         LowCardinality(String),
    connector_id            String,
    raw_event_id            Nullable(String),
    source_raw              Nullable(String),
    department              LowCardinality(Nullable(String)),
    location                LowCardinality(Nullable(String)),

    -- Classification
    category                LowCardinality(String),
    subcategory             LowCardinality(String),
    preliminary_severity    LowCardinality(String),
    final_severity          LowCardinality(Nullable(String)),
    ai_tags                 Array(String),

    -- Scoring
    anomaly_score           Nullable(Float32),
    severity_score          Nullable(Float32),
    embedding_vector        Array(Float32),

    -- Entities
    entities                String,  -- JSON array: [{type, canonical_id, name, role}]
    entity_resolution_status LowCardinality(Nullable(String)),

    -- Payload & context
    payload                 String,  -- JSON object — normalized source system fields
    graph_context           Nullable(String),  -- JSON — RCA-linked topology snapshot
    rca_summary             Nullable(String),  -- Claude-generated RCA text

    -- Pipeline metadata
    schema_version          LowCardinality(String),
    pipeline_stage          LowCardinality(String),

    -- Partition key derived columns (materialized for performance)
    event_date              Date    MATERIALIZED toDate(event_time),
    event_month             Date    MATERIALIZED toStartOfMonth(event_time)
)
ENGINE = ReplacingMergeTree(processing_time)
PARTITION BY (organization_id, event_month)
ORDER BY (organization_id, category, event_time, event_id)
TTL event_date + INTERVAL 365 DAY DELETE
SETTINGS
    index_granularity = 8192,
    merge_with_ttl_timeout = 3600;

-- ---------------------------------------------------------------------------
-- Materialized view: severity_counts_mv
-- Pre-aggregates event counts by org / severity / hour for dashboard queries.
-- ---------------------------------------------------------------------------
CREATE MATERIALIZED VIEW IF NOT EXISTS orqentra.severity_counts_mv
ENGINE = SummingMergeTree()
PARTITION BY (organization_id, toYYYYMM(hour))
ORDER BY (organization_id, final_severity, hour)
AS
SELECT
    organization_id,
    ifNull(final_severity, '')  AS final_severity,
    toStartOfHour(event_time)   AS hour,
    count()                     AS event_count
FROM orqentra.events
WHERE final_severity IS NOT NULL
GROUP BY organization_id, final_severity, hour;

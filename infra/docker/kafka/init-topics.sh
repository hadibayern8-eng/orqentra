#!/bin/bash
# =============================================================================
# Kafka topic initialization for local development
# Runs once via the kafka-init service after the broker is healthy.
#
# Naming convention:  orqentra.{stage}.{sub-topic}[.{qualifier}]
# Source of truth:    /docs/Orqentra_Master_Documentation.md §11
#                     /contracts/kafka-message-headers.md
#
# Local dev settings: replication-factor=1, partitions=3 (minimal)
# Production:         replication-factor=3, partitions scaled per throughput
# =============================================================================

set -e

BROKER="${KAFKA_BROKER:-kafka:9092}"
PARTITIONS=3
REPLICATION=1

create_topic() {
  local TOPIC=$1
  local RETENTION_MS=$2  # -1 = infinite

  echo "Creating topic: ${TOPIC}"
  kafka-topics \
    --bootstrap-server "${BROKER}" \
    --create \
    --if-not-exists \
    --topic "${TOPIC}" \
    --partitions "${PARTITIONS}" \
    --replication-factor "${REPLICATION}" \
    --config retention.ms="${RETENTION_MS}" \
    --config cleanup.policy=delete
}

echo "=== Waiting for Kafka broker at ${BROKER} ==="
kafka-broker-api-versions --bootstrap-server "${BROKER}" > /dev/null 2>&1
echo "=== Broker ready. Creating topics. ==="

# ---------------------------------------------------------------------------
# Ingestion layer — raw events from connectors
# Retention: 7 days (604800000 ms)
# ---------------------------------------------------------------------------
create_topic "orqentra.raw.events.erp"            604800000
create_topic "orqentra.raw.events.collaboration"  604800000
create_topic "orqentra.raw.events.security"       604800000
create_topic "orqentra.raw.events.infrastructure" 604800000
create_topic "orqentra.raw.events.industrial"     604800000

# ---------------------------------------------------------------------------
# Normalization pipeline — inter-stage topics
# Retention: 3 days (259200000 ms)
# ---------------------------------------------------------------------------
create_topic "orqentra.pipeline.validated"        259200000
create_topic "orqentra.pipeline.resolved"         259200000
create_topic "orqentra.pipeline.classified"       259200000

# ---------------------------------------------------------------------------
# Canonical UES stream — consumed by all downstream services
# Retention: 30 days (2592000000 ms)
# ---------------------------------------------------------------------------
create_topic "orqentra.normalized.events"         2592000000

# ---------------------------------------------------------------------------
# Intelligence layer
# ---------------------------------------------------------------------------
create_topic "orqentra.ai.anomalies"              7776000000   # 90 days
create_topic "orqentra.ai.anomaly_score_updates"  2592000000   # 30 days
create_topic "orqentra.ai.correlations"           7776000000   # 90 days
create_topic "orqentra.ai.forecasts"              31536000000  # 365 days

# ---------------------------------------------------------------------------
# Delivery layer
# Retention: 7 days (604800000 ms)
# ---------------------------------------------------------------------------
create_topic "orqentra.notifications.dispatch"    604800000
create_topic "orqentra.realtime.broadcast"        604800000

# ---------------------------------------------------------------------------
# Internal / system topics
# ---------------------------------------------------------------------------
create_topic "orqentra.enrich.backfill"           604800000    # 7 days
create_topic "orqentra.connector.health"          604800000    # 7 days
create_topic "orqentra.system.audit"              220752000000 # 7 years

# ---------------------------------------------------------------------------
# Dead Letter Queues — failed messages for inspection and replay
# Retention: 30 days (2592000000 ms)
# ---------------------------------------------------------------------------
create_topic "orqentra.dlq.ingest"                2592000000
create_topic "orqentra.dlq.pipeline"              2592000000
create_topic "orqentra.dlq.ai"                    2592000000
create_topic "orqentra.embedding.dlq"             2592000000

echo "=== All topics created successfully. ==="
kafka-topics --bootstrap-server "${BROKER}" --list

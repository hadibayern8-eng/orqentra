/**
 * Kafka topic name constants.
 * Naming convention: orqentra.{stage}.{sub-topic}[.{qualifier}]
 *
 * Source of truth: /docs/Orqentra_Master_Documentation.md §11
 *                  /contracts/kafka-message-headers.md
 *
 * These constants are the single source of truth — never hardcode topic
 * names in service code.
 */

export const KafkaTopic = {
  // --- Ingestion: raw events from connectors (retention: 7 days) ----------------
  RAW_EVENTS_ERP:            'orqentra.raw.events.erp',
  RAW_EVENTS_COLLABORATION:  'orqentra.raw.events.collaboration',
  RAW_EVENTS_SECURITY:       'orqentra.raw.events.security',
  RAW_EVENTS_INFRASTRUCTURE: 'orqentra.raw.events.infrastructure',
  RAW_EVENTS_INDUSTRIAL:     'orqentra.raw.events.industrial',

  // --- Normalization pipeline (retention: 3 days each) --------------------------
  PIPELINE_VALIDATED:        'orqentra.pipeline.validated',
  PIPELINE_RESOLVED:         'orqentra.pipeline.resolved',
  PIPELINE_CLASSIFIED:       'orqentra.pipeline.classified',

  // --- Canonical UES stream consumed by all downstream services (30 days) -------
  NORMALIZED_EVENTS:         'orqentra.normalized.events',

  // --- Intelligence layer --------------------------------------------------------
  AI_ANOMALIES:              'orqentra.ai.anomalies',              // 90 days
  AI_ANOMALY_SCORE_UPDATES:  'orqentra.ai.anomaly_score_updates',  // 30 days
  AI_CORRELATIONS:           'orqentra.ai.correlations',           // 90 days
  AI_FORECASTS:              'orqentra.ai.forecasts',              // 365 days

  // --- Delivery layer (retention: 7 days) ----------------------------------------
  NOTIFICATIONS_DISPATCH:    'orqentra.notifications.dispatch',
  REALTIME_BROADCAST:        'orqentra.realtime.broadcast',

  // --- Internal / system ---------------------------------------------------------
  ENRICH_BACKFILL:           'orqentra.enrich.backfill',           // 7 days
  CONNECTOR_HEALTH:          'orqentra.connector.health',          // 7 days
  SYSTEM_AUDIT:              'orqentra.system.audit',              // 7 years

  // --- Dead letter queues (retention: 30 days each) ------------------------------
  DLQ_INGEST:                'orqentra.dlq.ingest',
  DLQ_PIPELINE:              'orqentra.dlq.pipeline',
  DLQ_AI:                    'orqentra.dlq.ai',
  EMBEDDING_DLQ:             'orqentra.embedding.dlq',
} as const;

export type KafkaTopic = (typeof KafkaTopic)[keyof typeof KafkaTopic];

/** Returns the raw.events topic for a given connector type. */
export function rawEventsTopic(
  connectorType: 'erp' | 'collaboration' | 'security' | 'infrastructure' | 'industrial',
): string {
  return `orqentra.raw.events.${connectorType}`;
}

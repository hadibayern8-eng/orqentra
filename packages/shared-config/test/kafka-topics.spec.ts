import { KafkaTopic, rawEventsTopic } from '../src/kafka-topics.js';

describe('KafkaTopic constants', () => {
  it('all topic values follow the orqentra.{stage}.{sub} naming convention', () => {
    for (const topic of Object.values(KafkaTopic)) {
      expect(topic).toMatch(/^orqentra\./);
    }
  });

  it('exposes the canonical normalized events topic', () => {
    expect(KafkaTopic.NORMALIZED_EVENTS).toBe('orqentra.normalized.events');
  });

  it('exposes pipeline stage topics with accepted names', () => {
    expect(KafkaTopic.PIPELINE_VALIDATED).toBe('orqentra.pipeline.validated');
    expect(KafkaTopic.PIPELINE_RESOLVED).toBe('orqentra.pipeline.resolved');
    expect(KafkaTopic.PIPELINE_CLASSIFIED).toBe('orqentra.pipeline.classified');
  });

  it('exposes AI topics with correct names', () => {
    expect(KafkaTopic.AI_ANOMALIES).toBe('orqentra.ai.anomalies');
    expect(KafkaTopic.AI_ANOMALY_SCORE_UPDATES).toBe('orqentra.ai.anomaly_score_updates');
    expect(KafkaTopic.AI_CORRELATIONS).toBe('orqentra.ai.correlations');
    expect(KafkaTopic.AI_FORECASTS).toBe('orqentra.ai.forecasts');
  });

  it('exposes delivery topics with correct names', () => {
    expect(KafkaTopic.NOTIFICATIONS_DISPATCH).toBe('orqentra.notifications.dispatch');
    expect(KafkaTopic.REALTIME_BROADCAST).toBe('orqentra.realtime.broadcast');
  });

  it('exposes system topics with correct names', () => {
    expect(KafkaTopic.ENRICH_BACKFILL).toBe('orqentra.enrich.backfill');
    expect(KafkaTopic.CONNECTOR_HEALTH).toBe('orqentra.connector.health');
    expect(KafkaTopic.SYSTEM_AUDIT).toBe('orqentra.system.audit');
  });

  it('exposes all DLQ topics with orqentra.dlq.{service} naming order', () => {
    expect(KafkaTopic.DLQ_INGEST).toBe('orqentra.dlq.ingest');
    expect(KafkaTopic.DLQ_PIPELINE).toBe('orqentra.dlq.pipeline');
    expect(KafkaTopic.DLQ_AI).toBe('orqentra.dlq.ai');
    expect(KafkaTopic.EMBEDDING_DLQ).toBe('orqentra.embedding.dlq');
  });

  it('exposes all raw event topics per connector category', () => {
    expect(KafkaTopic.RAW_EVENTS_ERP).toBe('orqentra.raw.events.erp');
    expect(KafkaTopic.RAW_EVENTS_COLLABORATION).toBe('orqentra.raw.events.collaboration');
    expect(KafkaTopic.RAW_EVENTS_SECURITY).toBe('orqentra.raw.events.security');
    expect(KafkaTopic.RAW_EVENTS_INFRASTRUCTURE).toBe('orqentra.raw.events.infrastructure');
    expect(KafkaTopic.RAW_EVENTS_INDUSTRIAL).toBe('orqentra.raw.events.industrial');
  });
});

describe('rawEventsTopic', () => {
  it('returns the correct topic for each connector type', () => {
    expect(rawEventsTopic('erp')).toBe('orqentra.raw.events.erp');
    expect(rawEventsTopic('collaboration')).toBe('orqentra.raw.events.collaboration');
    expect(rawEventsTopic('security')).toBe('orqentra.raw.events.security');
    expect(rawEventsTopic('infrastructure')).toBe('orqentra.raw.events.infrastructure');
    expect(rawEventsTopic('industrial')).toBe('orqentra.raw.events.industrial');
  });
});

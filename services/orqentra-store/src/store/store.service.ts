import { Injectable, Logger, OnModuleInit, OnModuleDestroy } from '@nestjs/common';
import { JoinService } from './join.service';
import { ClickHouseWriterService } from './clickhouse.writer';
import { BatchBuffer } from './batch.buffer';
import { StoredEvent } from './interfaces/stored-event.interface';
import { JoinEntry, NormalizedEventShape } from './interfaces/join-entry.interface';
import { AnomalyEvent } from './interfaces/anomaly-event.interface';
import { CorrelationRecord } from './interfaces/correlation-record.interface';
import { ForecastRecord } from './interfaces/forecast-record.interface';
import { PartitionCommitTracker, SourceHandle } from './partition-commit-tracker';

/**
 * One row awaiting its ClickHouse write, with the source records it will retire. Their handles are
 * completed only after the write succeeds - for a joined row, BOTH streams' records.
 */
interface PendingWrite {
  event: StoredEvent;
  handles: SourceHandle[];
}

function completeAll(handles: SourceHandle[]): void {
  for (const h of handles) h.sink.complete(h);
}

@Injectable()
export class StoreService implements OnModuleInit, OnModuleDestroy {
  private readonly logger = new Logger(StoreService.name);

  private buffer!: BatchBuffer<PendingWrite>;
  private drainInterval!: ReturnType<typeof setInterval>;
  private timeoutInterval!: ReturnType<typeof setInterval>;

  // One contiguous commit watermark per consumer (normalized, anomalies), retried from the tick.
  private readonly trackers = new Set<PartitionCommitTracker>();

  private readonly joinWindowMs: number;
  private readonly batchMaxSize: number;
  private readonly batchMaxAgeMs: number;

  constructor(
    private readonly joinService: JoinService,
    private readonly writer: ClickHouseWriterService,
  ) {
    this.joinWindowMs = parseInt(process.env.JOIN_WINDOW_MS ?? '60000');
    this.batchMaxSize = parseInt(process.env.BATCH_MAX_SIZE ?? '500');
    this.batchMaxAgeMs = parseInt(process.env.BATCH_MAX_AGE_MS ?? '100');
  }

  onModuleInit(): void {
    // A failed write keeps its snapshot and retries it (see BatchBuffer); nothing is dropped.
    this.buffer = new BatchBuffer<PendingWrite>(this.batchMaxSize, (items) => this.writeBatch(items));

    // Every BATCH_MAX_AGE_MS (100ms): drain complete joins, start a write if none is in flight, and
    // retry any commit watermark Kafka has not confirmed yet.
    this.drainInterval = setInterval(() => {
      this.drainComplete();
      void this.buffer.flush();
      for (const t of this.trackers) t.flushCommits();
    }, this.batchMaxAgeMs);

    // Normalized events that never received an anomaly, and anomalies that never received their event
    this.timeoutInterval = setInterval(() => {
      this.drainTimedOut();
      this.drainOrphanAnomalies();
    }, 5000);
  }

  /**
   * Shutdown: stop the timers, let an in-flight write finish (its handles complete only if it
   * succeeded), then make a best-effort commit of the currently valid watermarks. Rows still queued
   * or waiting in the join window were never marked done, so they stay uncommitted and are replayed.
   */
  async onModuleDestroy(): Promise<void> {
    clearInterval(this.drainInterval);
    clearInterval(this.timeoutInterval);
    await this.buffer?.stop();
    for (const t of this.trackers) t.flushCommits();
  }

  /** A consumer registers its tracker so the store tick can retry unconfirmed commits. */
  registerCommitTracker(tracker: PartitionCommitTracker): void {
    this.trackers.add(tracker);
  }

  receiveNormalized(event: NormalizedEventShape, handle?: SourceHandle): void {
    this.joinService.receiveNormalized(event.event_id, event, handle);
  }

  receiveAnomaly(
    eventId: string,
    _organizationId: string,
    anomaly: AnomalyEvent,
    handle?: SourceHandle,
  ): void {
    this.joinService.receiveAnomaly(eventId, anomaly, handle);
  }

  private drainComplete(): void {
    const ready = this.joinService.drainComplete();
    for (const entry of ready) {
      this.enqueueEntry(entry, true);
    }
  }

  private drainTimedOut(): void {
    const timedOut = this.joinService.drainTimedOut(this.joinWindowMs);
    for (const entry of timedOut) {
      this.enqueueEntry(entry, false);
    }
  }

  /**
   * An anomaly whose normalized event never arrived within its own window is deliberately SKIPPED:
   * no row, no retroactive update (recorded debt). Its offsets complete so they cannot hold the
   * anomaly partition's commit watermark forever.
   */
  private drainOrphanAnomalies(): void {
    for (const entry of this.joinService.drainOrphanAnomalies(this.joinWindowMs)) {
      this.logger.warn(
        JSON.stringify({
          msg: 'Orphan anomaly skipped: no normalized event within the join window',
          event_id: entry.anomaly?.event_id,
          organization_id: entry.anomaly?.organization_id,
          source_records: entry.anomalyHandles.length,
        }),
      );
      completeAll(entry.anomalyHandles);
    }
  }

  private enqueueEntry(entry: JoinEntry, joinComplete: boolean): void {
    if (!entry.normalized) return;
    const stored = this.assembleStoredEvent(entry, joinComplete);
    this.buffer.add({ event: stored, handles: [...entry.normalizedHandles, ...entry.anomalyHandles] });
  }

  assembleStoredEvent(entry: JoinEntry, joinComplete: boolean): StoredEvent {
    const { normalized, anomaly } = entry;
    if (!normalized) {
      throw new Error('Cannot assemble StoredEvent without a normalized event');
    }
    return {
      event_id: normalized.event_id,
      schema_version: normalized.schema_version,
      raw_event_id: normalized.raw_event_id ?? null,
      correlation_id: normalized.correlation_id ?? null,
      source_idempotency_key: normalized.source_idempotency_key,
      organization_id: normalized.organization_id,
      event_time: normalized.event_time,
      processing_time: normalized.processing_time,
      arrival_lag_sec: normalized.arrival_lag_sec,
      is_late_arrival: normalized.is_late_arrival,
      source_system: normalized.source_system,
      source_raw: normalized.source_raw ?? null,
      source_category: normalized.source_category,
      connector_id: normalized.connector_id,
      department: normalized.department ?? null,
      location: normalized.location ?? null,
      category: normalized.category,
      subcategory: normalized.subcategory,
      preliminary_severity: normalized.preliminary_severity,
      final_severity: anomaly?.final_severity ?? null,
      severity_score: anomaly?.severity_score ?? null,
      entities: normalized.entities,
      entity_resolution_status: normalized.entity_resolution_status ?? null,
      payload: normalized.payload,
      business_impact: normalized.business_impact,
      related_event_ids: normalized.related_event_ids,
      parent_event_id: normalized.parent_event_id,
      causal_chain_id: normalized.causal_chain_id,
      ai_tags: normalized.ai_tags ?? null,
      anomaly_score: anomaly?.anomaly_score ?? null,
      embedding_stored: normalized.embedding_stored,
      embedding_decided_at: normalized.embedding_decided_at,
      embedding_score_at_decision: normalized.embedding_score_at_decision,
      forecast_model_ids: normalized.forecast_model_ids,
      resolution: normalized.resolution,
      stored_at: new Date().toISOString(),
      join_complete: joinComplete,
    };
  }

  private async writeBatch(items: PendingWrite[]): Promise<void> {
    const rows = items.map((i) => i.event);

    // ClickHouse write first. If it throws, NO handle completes and the buffer retains this batch.
    // At-least-once, not exactly-once: a replay can write the same event_id again. orqentra.events is
    // ReplacingMergeTree(processing_time) ORDER BY (organization_id, category, event_time, event_id),
    // so such copies converge by event_id on merge and under FINAL - it does NOT dedup on
    // source_idempotency_key. Rows the writer skips for a bad timestamp complete with the batch.
    await this.writer.insertEvents(rows);

    this.logger.log(
      JSON.stringify({
        msg: 'Batch written to ClickHouse',
        count: rows.length,
        join_complete_count: rows.filter((r) => r.join_complete).length,
        org_ids: [...new Set(rows.map((r) => r.organization_id))],
      }),
    );

    // Only now are these source records done; each tracker commits only a contiguous watermark.
    completeAll(items.flatMap((i) => i.handles));
  }

  async storeCorrelation(record: CorrelationRecord): Promise<void> {
    await this.writer.insertCorrelation(record);
  }

  async storeForecastResult(record: ForecastRecord): Promise<void> {
    await this.writer.insertForecastResult(record);
  }

  /** Flush buffer immediately — used for testing and graceful shutdown. */
  async flushBuffer(): Promise<void> {
    await this.buffer.flush();
  }
}

import { Injectable, Logger, OnModuleInit, OnModuleDestroy } from '@nestjs/common';
import { JoinService } from './join.service';
import { ClickHouseWriterService } from './clickhouse.writer';
import { BatchBuffer } from './batch.buffer';
import { StoredEvent } from './interfaces/stored-event.interface';
import { JoinEntry, NormalizedEventShape } from './interfaces/join-entry.interface';
import { AnomalyEvent } from './interfaces/anomaly-event.interface';
import { CorrelationRecord } from './interfaces/correlation-record.interface';
import { ForecastRecord } from './interfaces/forecast-record.interface';

interface PendingWrite {
  event: StoredEvent;
  commitFns: Array<() => Promise<void>>;
}

@Injectable()
export class StoreService implements OnModuleInit, OnModuleDestroy {
  private readonly logger = new Logger(StoreService.name);

  private buffer!: BatchBuffer<PendingWrite>;
  private drainInterval!: ReturnType<typeof setInterval>;
  private timeoutInterval!: ReturnType<typeof setInterval>;

  // Track pending Kafka offset commit functions keyed by event_id.
  // Committed only after successful ClickHouse write.
  private readonly pendingNormalizedCommits = new Map<string, () => Promise<void>>();
  private readonly pendingAnomalyCommits = new Map<string, () => Promise<void>>();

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
    // maxAgeMs = 0: time-based flush driven by drainInterval below, not internally
    this.buffer = new BatchBuffer<PendingWrite>(
      this.batchMaxSize,
      0,
      (items) => this.writeBatch(items),
    );

    // Drain complete joins and flush batch every BATCH_MAX_AGE_MS (100ms)
    this.drainInterval = setInterval(() => {
      this.drainComplete();
      void this.buffer.flush().catch((err: unknown) => {
        this.logger.error(
          JSON.stringify({ msg: 'Batch flush error', error: String(err) }),
        );
      });
    }, this.batchMaxAgeMs);

    // Flush normalized events that never received an anomaly within the join window
    this.timeoutInterval = setInterval(() => {
      this.drainTimedOut();
    }, 5000);
  }

  onModuleDestroy(): void {
    clearInterval(this.drainInterval);
    clearInterval(this.timeoutInterval);
  }

  receiveNormalized(event: NormalizedEventShape, commitFn?: () => Promise<void>): void {
    this.joinService.receiveNormalized(event.event_id, event);
    if (commitFn) {
      this.pendingNormalizedCommits.set(event.event_id, commitFn);
    }
  }

  receiveAnomaly(
    eventId: string,
    _organizationId: string,
    anomaly: AnomalyEvent,
    commitFn?: () => Promise<void>,
  ): void {
    this.joinService.receiveAnomaly(eventId, anomaly);
    if (commitFn) {
      this.pendingAnomalyCommits.set(eventId, commitFn);
    }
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

  private enqueueEntry(entry: JoinEntry, joinComplete: boolean): void {
    if (!entry.normalized) return;
    const eventId = entry.normalized.event_id;
    const stored = this.assembleStoredEvent(entry, joinComplete);

    const commitFns: Array<() => Promise<void>> = [];
    const normFn = this.pendingNormalizedCommits.get(eventId);
    const anomFn = this.pendingAnomalyCommits.get(eventId);
    if (normFn) { commitFns.push(normFn); this.pendingNormalizedCommits.delete(eventId); }
    if (anomFn) { commitFns.push(anomFn); this.pendingAnomalyCommits.delete(eventId); }

    this.buffer.add({ event: stored, commitFns });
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

    // ClickHouse write — Kafka offsets committed only after this succeeds.
    // ClickHouse ReplacingMergeTree on source_idempotency_key handles duplicate
    // rows from Kafka replays transparently.
    await this.writer.insertEvents(rows);

    this.logger.log(
      JSON.stringify({
        msg: 'Batch written to ClickHouse',
        count: rows.length,
        join_complete_count: rows.filter((r) => r.join_complete).length,
        org_ids: [...new Set(rows.map((r) => r.organization_id))],
      }),
    );

    // Commit Kafka offsets — reached only on write success
    const allCommits = items.flatMap((i) => i.commitFns);
    await Promise.all(allCommits.map((fn) => fn()));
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

import { Injectable, Logger, OnModuleInit, OnModuleDestroy } from '@nestjs/common';
import { createClient, ClickHouseClient } from '@clickhouse/client';
import { StoredEvent } from './interfaces/stored-event.interface';
import { CorrelationRecord } from './interfaces/correlation-record.interface';
import { ForecastRecord } from './interfaces/forecast-record.interface';
import { normalizeToClickHouseDateTime } from './timestamp.utils';

@Injectable()
export class ClickHouseWriterService implements OnModuleInit, OnModuleDestroy {
  private readonly logger = new Logger(ClickHouseWriterService.name);
  private client!: ClickHouseClient;

  private readonly eventsTable: string;
  private readonly correlationsTable: string;
  private readonly forecastsTable: string;

  constructor() {
    this.eventsTable = process.env.CLICKHOUSE_EVENTS_TABLE ?? 'orqentra_events';
    this.correlationsTable = process.env.CLICKHOUSE_CORRELATIONS_TABLE ?? 'orqentra_correlations';
    this.forecastsTable = process.env.CLICKHOUSE_FORECASTS_TABLE ?? 'orqentra_forecast_results';
  }

  onModuleInit(): void {
    this.client = createClient({
      url: process.env.CLICKHOUSE_URL ?? 'http://localhost:8123',
      username: process.env.CLICKHOUSE_USERNAME ?? 'default',
      password: process.env.CLICKHOUSE_PASSWORD ?? '',
      database: process.env.CLICKHOUSE_DATABASE ?? 'orqentra',
    });
    this.logger.log('ClickHouse client initialized');
  }

  // Maps a StoredEvent to the exact columns in orqentra.events.
  // Serializes entities/payload to JSON strings (ClickHouse String type);
  // converts ai_tags null → [] (ClickHouse Array(String) is non-nullable);
  // normalizes all DateTime64 timestamps to 'YYYY-MM-DD HH:mm:ss.SSS' format.
  // Extra StoredEvent fields not in the table are intentionally excluded.
  private toRow(event: StoredEvent): Record<string, unknown> {
    return {
      event_id: event.event_id,
      correlation_id: event.correlation_id ?? null,
      source_idempotency_key: event.source_idempotency_key,
      organization_id: event.organization_id,
      event_time: normalizeToClickHouseDateTime(event.event_time),
      processing_time: normalizeToClickHouseDateTime(event.processing_time),
      source_system: event.source_system,
      source_category: event.source_category,
      connector_id: event.connector_id,
      raw_event_id: event.raw_event_id ?? null,
      source_raw: event.source_raw ?? null,
      department: event.department ?? null,
      location: event.location ?? null,
      category: event.category,
      subcategory: event.subcategory,
      preliminary_severity: event.preliminary_severity,
      final_severity: event.final_severity ?? null,
      ai_tags: event.ai_tags ?? [],
      anomaly_score: event.anomaly_score ?? null,
      severity_score: event.severity_score ?? null,
      embedding_vector: [],
      entities: JSON.stringify(event.entities),
      entity_resolution_status: event.entity_resolution_status ?? null,
      payload: JSON.stringify(event.payload),
      graph_context: null,
      rca_summary: null,
      schema_version: event.schema_version,
      pipeline_stage: 'store',
    };
  }

  async insertEvents(rows: StoredEvent[]): Promise<void> {
    if (rows.length === 0) return;

    // Serialize each row individually so a bad timestamp on one event
    // cannot poison the entire batch.
    const mapped: Record<string, unknown>[] = [];
    for (const r of rows) {
      try {
        mapped.push(this.toRow(r));
      } catch (err) {
        this.logger.error(
          JSON.stringify({
            msg: 'Skipping event — row serialization failed',
            event_id: r.event_id,
            error: String(err),
          }),
        );
      }
    }

    if (mapped.length === 0) return;

    await this.client.insert({
      table: this.eventsTable,
      values: mapped,
      format: 'JSONEachRow',
    });
    this.logger.log(
      JSON.stringify({
        msg: 'Batch inserted to ClickHouse',
        table: this.eventsTable,
        inserted: mapped.length,
        skipped: rows.length - mapped.length,
      }),
    );
  }

  async insertCorrelation(record: CorrelationRecord): Promise<void> {
    await this.client.insert({
      table: this.correlationsTable,
      values: [record as unknown as Record<string, unknown>],
      format: 'JSONEachRow',
    });
    this.logger.log(
      JSON.stringify({
        msg: 'Correlation record inserted',
        table: this.correlationsTable,
        correlation_id: record.correlation_id,
      }),
    );
  }

  async insertForecastResult(record: ForecastRecord): Promise<void> {
    await this.client.insert({
      table: this.forecastsTable,
      values: [record as unknown as Record<string, unknown>],
      format: 'JSONEachRow',
    });
    this.logger.log(
      JSON.stringify({
        msg: 'Forecast result inserted',
        table: this.forecastsTable,
        forecast_id: record.forecast_id,
      }),
    );
  }

  async onModuleDestroy(): Promise<void> {
    await this.client.close();
  }
}

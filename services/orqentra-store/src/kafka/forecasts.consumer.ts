import { Injectable, Logger, OnModuleInit, OnModuleDestroy } from '@nestjs/common';
import { Kafka, Consumer } from 'kafkajs';
import { StoreService } from '../store/store.service';
import { ForecastRecord } from '../store/interfaces/forecast-record.interface';

/**
 * Placeholder consumer for orqentra.ai.forecasts.
 * Writes forecast evaluation results produced by orqentra-forecast to ClickHouse.
 * TODO: add DLQ handling and schema validation for ForecastRecord.
 */
@Injectable()
export class ForecastsConsumer implements OnModuleInit, OnModuleDestroy {
  private readonly logger = new Logger(ForecastsConsumer.name);
  private consumer!: Consumer;

  private readonly topic: string;
  private readonly brokers: string[];

  constructor(private readonly storeService: StoreService) {
    this.topic = process.env.KAFKA_FORECASTS_TOPIC ?? 'orqentra.ai.forecasts';
    this.brokers = (process.env.KAFKA_BROKERS ?? 'localhost:9092').split(',');
  }

  async onModuleInit(): Promise<void> {
    const kafka = new Kafka({
      clientId: `${process.env.KAFKA_CLIENT_ID ?? 'orqentra-store'}-forecasts`,
      brokers: this.brokers,
    });

    this.consumer = kafka.consumer({
      groupId: `${process.env.KAFKA_CONSUMER_GROUP ?? 'orqentra-store'}-forecasts`,
    });

    await this.consumer.connect();
    await this.consumer.subscribe({ topic: this.topic, fromBeginning: false });

    await this.consumer.run({
      autoCommit: false,
      eachMessage: async ({ topic, partition, message, heartbeat }) => {
        await heartbeat();
        if (!message.value) return;

        let parsed: unknown;
        try {
          parsed = JSON.parse(message.value.toString()) as unknown;
        } catch {
          this.logger.warn(
            JSON.stringify({ msg: 'Failed to parse forecast record JSON', topic, partition }),
          );
          return;
        }

        const record = parsed as ForecastRecord;
        const offsetToCommit = (BigInt(message.offset) + 1n).toString();

        // Commit only after successful ClickHouse write
        await this.storeService.storeForecastResult(record);
        await this.consumer.commitOffsets([{ topic, partition, offset: offsetToCommit }]);

        this.logger.log(
          JSON.stringify({
            msg: 'Forecast result stored',
            forecast_id: record.forecast_id,
            organization_id: record.organization_id,
            probability: record.probability,
          }),
        );
      },
    });

    this.logger.log(`ForecastsConsumer subscribed to ${this.topic}`);
  }

  async onModuleDestroy(): Promise<void> {
    await this.consumer?.disconnect();
  }
}

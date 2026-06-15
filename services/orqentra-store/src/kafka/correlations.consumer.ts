import { Injectable, Logger, OnModuleInit, OnModuleDestroy } from '@nestjs/common';
import { Kafka, Consumer } from 'kafkajs';
import { StoreService } from '../store/store.service';
import { CorrelationRecord } from '../store/interfaces/correlation-record.interface';

/**
 * Placeholder consumer for orqentra.ai.correlations.
 * Writes RCA results produced by orqentra-correlate to ClickHouse.
 * TODO: add DLQ handling and schema validation for CorrelationRecord.
 */
@Injectable()
export class CorrelationsConsumer implements OnModuleInit, OnModuleDestroy {
  private readonly logger = new Logger(CorrelationsConsumer.name);
  private consumer!: Consumer;

  private readonly topic: string;
  private readonly brokers: string[];

  constructor(private readonly storeService: StoreService) {
    this.topic = process.env.KAFKA_CORRELATIONS_TOPIC ?? 'orqentra.ai.correlations';
    this.brokers = (process.env.KAFKA_BROKERS ?? 'localhost:9092').split(',');
  }

  async onModuleInit(): Promise<void> {
    const kafka = new Kafka({
      clientId: `${process.env.KAFKA_CLIENT_ID ?? 'orqentra-store'}-correlations`,
      brokers: this.brokers,
    });

    this.consumer = kafka.consumer({
      groupId: `${process.env.KAFKA_CONSUMER_GROUP ?? 'orqentra-store'}-correlations`,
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
            JSON.stringify({ msg: 'Failed to parse correlation record JSON', topic, partition }),
          );
          return;
        }

        const record = parsed as CorrelationRecord;
        const offsetToCommit = (BigInt(message.offset) + 1n).toString();

        // Commit only after successful ClickHouse write
        await this.storeService.storeCorrelation(record);
        await this.consumer.commitOffsets([{ topic, partition, offset: offsetToCommit }]);

        this.logger.log(
          JSON.stringify({
            msg: 'Correlation record stored',
            correlation_id: record.correlation_id,
            organization_id: record.organization_id,
          }),
        );
      },
    });

    this.logger.log(`CorrelationsConsumer subscribed to ${this.topic}`);
  }

  async onModuleDestroy(): Promise<void> {
    await this.consumer?.disconnect();
  }
}

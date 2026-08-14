import { Injectable, Logger, OnModuleInit, OnModuleDestroy } from '@nestjs/common';
import { Kafka, Consumer } from 'kafkajs';
import { StoreService } from '../store/store.service';
import { NormalizedEventShape } from '../store/interfaces/join-entry.interface';

@Injectable()
export class NormalizedConsumer implements OnModuleInit, OnModuleDestroy {

  // Connection state and processing progress, maintained in-process so /health/ready
  // stays cheap and makes no dependency call per request.
  private connected = false;
  private lastProcessedAt: Date | null = null;

  isConnected(): boolean {
    return this.connected;
  }

  getLastProcessedAt(): Date | null {
    return this.lastProcessedAt;
  }
  private readonly logger = new Logger(NormalizedConsumer.name);
  private consumer!: Consumer;

  private readonly topic: string;
  private readonly brokers: string[];

  constructor(private readonly storeService: StoreService) {
    this.topic = process.env.KAFKA_NORMALIZED_TOPIC ?? 'orqentra.normalized.events';
    this.brokers = (process.env.KAFKA_BROKERS ?? 'localhost:9092').split(',');
  }

  async onModuleInit(): Promise<void> {
    const kafka = new Kafka({
      clientId: process.env.KAFKA_CLIENT_ID ?? 'orqentra-store',
      brokers: this.brokers,
    });

    this.consumer = kafka.consumer({
      groupId: `${process.env.KAFKA_CONSUMER_GROUP ?? 'orqentra-store'}-normalized`,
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
            JSON.stringify({ msg: 'Failed to parse normalized event JSON', topic, partition, offset: message.offset }),
          );
          return;
        }

        const event = parsed as NormalizedEventShape;
        const offsetToCommit = (BigInt(message.offset) + 1n).toString();
        const commitFn = () =>
          this.consumer.commitOffsets([{ topic, partition, offset: offsetToCommit }]);

        this.storeService.receiveNormalized(event, commitFn);

        this.logger.debug(
          JSON.stringify({
            msg: 'Normalized event received',
            event_id: event.event_id,
            organization_id: event.organization_id,
            partition,
            offset: message.offset,
          }),
        );
        this.lastProcessedAt = new Date();
      },
    });

    this.connected = true;

    this.logger.log(`NormalizedConsumer subscribed to ${this.topic}`);
  }

  async onModuleDestroy(): Promise<void> {
    this.connected = false;
    await this.consumer?.disconnect();
  }
}

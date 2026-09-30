import { Injectable, Logger, OnModuleDestroy, OnModuleInit } from '@nestjs/common';
import { Kafka, Consumer } from 'kafkajs';
import { EnrichService } from '../enrich/enrich.service';

@Injectable()
export class KafkaConsumerService implements OnModuleInit, OnModuleDestroy {
  private readonly logger = new Logger(KafkaConsumerService.name);
  private readonly consumer: Consumer;

  // Connection state and processing progress, maintained in-process so /health/ready
  // is cheap: it reports what the service already knows and never makes a dependency
  // call per request.
  private connected = false;
  private lastProcessedAt: Date | null = null;

  isConnected(): boolean {
    return this.connected;
  }

  getLastProcessedAt(): Date | null {
    return this.lastProcessedAt;
  }


  constructor(private readonly enrichService: EnrichService) {
    const kafka = new Kafka({
      clientId: process.env.KAFKA_CLIENT_ID ?? 'orqentra-enrich',
      brokers: (process.env.KAFKA_BROKERS ?? 'localhost:9092').split(','),
      logCreator: () => () => {},
    });
    this.consumer = kafka.consumer({
      groupId: process.env.KAFKA_CONSUMER_GROUP ?? 'orqentra-enrich',
    });
  }

  async onModuleInit(): Promise<void> {
    await this.consumer.connect();

    const topic = process.env.KAFKA_CLASSIFIED_TOPIC ?? 'orqentra.pipeline.classified';
    await this.consumer.subscribe({ topics: [topic], fromBeginning: false });

    this.logger.log(`Kafka consumer subscribed to ${topic}`);

    await this.consumer.run({
      eachMessage: async ({ topic: t, partition, message }) => {
        // The record goes in exactly as received. A refusal returns only once its DLQ publication is durable; any
        // failure throws, so KafkaJS leaves the offset uncommitted and redelivers — never a silent skip.
        await this.enrichService.handleRecord({
          topic: t,
          partition,
          offset: message.offset,
          value: message.value,
          headers: message.headers,
        });
        this.lastProcessedAt = new Date();
      },
    });

    this.connected = true;
  }

  async onModuleDestroy(): Promise<void> {
    this.connected = false;
    await this.consumer.disconnect();
  }
}

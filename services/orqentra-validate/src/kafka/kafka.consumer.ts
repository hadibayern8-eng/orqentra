import { Injectable, Logger, OnModuleDestroy, OnModuleInit } from '@nestjs/common';
import { Kafka, Consumer } from 'kafkajs';
import { ValidationService } from '../validation/validation.service';
import { RAW_EVENTS_TOPIC_PATTERN } from './raw-topics';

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

  constructor(private readonly validationService: ValidationService) {
    const kafka = new Kafka({
      clientId: process.env.KAFKA_CLIENT_ID ?? 'orqentra-validate',
      brokers: (process.env.KAFKA_BROKERS ?? 'localhost:9092').split(','),
      logCreator: () => () => {},
    });
    this.consumer = kafka.consumer({
      groupId: process.env.KAFKA_CONSUMER_GROUP ?? 'orqentra-validate',
    });
  }

  async onModuleInit(): Promise<void> {
    await this.consumer.connect();

    // Subscribe to all raw event category topics using a regex pattern (shared with the raw-backlog barrier tool)
    await this.consumer.subscribe({
      topics: [RAW_EVENTS_TOPIC_PATTERN],
      fromBeginning: false,
    });

    this.logger.log('Kafka consumer subscribed to orqentra.raw.events.*');

    await this.consumer.run({
      eachMessage: async ({ topic, partition, message }) => {
        // The record goes in exactly as received. A refusal returns only once its DLQ publication is durable;
        // any failure throws, so KafkaJS leaves the offset uncommitted and redelivers — never a silent skip.
        await this.validationService.handleRecord({
          topic,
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

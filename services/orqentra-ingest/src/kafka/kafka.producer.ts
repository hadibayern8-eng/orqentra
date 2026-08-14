import { Injectable, Logger, OnModuleDestroy, OnModuleInit } from '@nestjs/common';
import { Kafka, Producer, ProducerRecord } from 'kafkajs';

export interface KafkaPublishOptions {
  topic: string;
  key: string;
  value: unknown;
  headers: Record<string, string>;
}

@Injectable()
export class KafkaProducerService implements OnModuleInit, OnModuleDestroy {
  private readonly logger = new Logger(KafkaProducerService.name);
  private readonly producer: Producer;

  // Producer connectivity and last accepted event, tracked in-process. orqentra-ingest
  // is an HTTP producer with NO Kafka consumer group, so it never reports members or lag.
  private connected = false;
  private lastAcceptedAt: Date | null = null;

  isConnected(): boolean {
    return this.connected;
  }

  getLastAcceptedAt(): Date | null {
    return this.lastAcceptedAt;
  }

  constructor() {
    const kafka = new Kafka({
      clientId: process.env.KAFKA_CLIENT_ID ?? 'orqentra-ingest',
      brokers: (process.env.KAFKA_BROKERS ?? 'localhost:9092').split(','),
      // Suppress kafkajs internal logs — structured logs come from this service
      logCreator: () => () => {},
    });
    this.producer = kafka.producer();
  }

  async onModuleInit(): Promise<void> {
    await this.producer.connect();
    this.connected = true;
    this.logger.log('Kafka producer connected');
  }

  async onModuleDestroy(): Promise<void> {
    this.connected = false;
    await this.producer.disconnect();
    this.logger.log('Kafka producer disconnected');
  }

  async publish(options: KafkaPublishOptions): Promise<void> {
    const record: ProducerRecord = {
      topic: options.topic,
      messages: [
        {
          key: options.key,
          value: JSON.stringify(options.value),
          headers: options.headers,
        },
      ],
    };
    await this.producer.send(record);
    this.logger.debug(`Published to ${options.topic} [key=${options.key}]`);
    this.lastAcceptedAt = new Date();
  }
}

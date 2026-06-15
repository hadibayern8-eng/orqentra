import { Injectable, Logger, OnModuleDestroy, OnModuleInit } from '@nestjs/common';
import { Kafka, Consumer, KafkaMessage } from 'kafkajs';
import { ValidationService } from '../validation/validation.service';

@Injectable()
export class KafkaConsumerService implements OnModuleInit, OnModuleDestroy {
  private readonly logger = new Logger(KafkaConsumerService.name);
  private readonly consumer: Consumer;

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

    // Subscribe to all raw event category topics using a regex pattern
    await this.consumer.subscribe({
      topics: [/^orqentra\.raw\.events\./],
      fromBeginning: false,
    });

    this.logger.log('Kafka consumer subscribed to orqentra.raw.events.*');

    await this.consumer.run({
      eachMessage: async ({ topic, message }) => {
        await this.handleMessage(topic, message);
      },
    });
  }

  async onModuleDestroy(): Promise<void> {
    await this.consumer.disconnect();
  }

  private async handleMessage(topic: string, message: KafkaMessage): Promise<void> {
    const requestId =
      message.headers?.request_id?.toString() ?? crypto.randomUUID();

    let raw: unknown;
    try {
      raw = JSON.parse(message.value?.toString() ?? '{}');
    } catch {
      this.logger.error(
        JSON.stringify({
          msg: 'Failed to parse Kafka message — skipping',
          topic,
          request_id: requestId,
        }),
      );
      return;
    }

    await this.validationService.validate(raw, requestId);
  }
}

import { Injectable, Logger, OnModuleDestroy, OnModuleInit } from '@nestjs/common';
import { Kafka, Consumer, KafkaMessage } from 'kafkajs';
import { ClassificationService } from '../classification/classification.service';

@Injectable()
export class KafkaConsumerService implements OnModuleInit, OnModuleDestroy {
  private readonly logger = new Logger(KafkaConsumerService.name);
  private readonly consumer: Consumer;

  constructor(private readonly classificationService: ClassificationService) {
    const kafka = new Kafka({
      clientId: process.env.KAFKA_CLIENT_ID ?? 'orqentra-classify',
      brokers: (process.env.KAFKA_BROKERS ?? 'localhost:9092').split(','),
      logCreator: () => () => {},
    });
    this.consumer = kafka.consumer({
      groupId: process.env.KAFKA_CONSUMER_GROUP ?? 'orqentra-classify',
    });
  }

  async onModuleInit(): Promise<void> {
    await this.consumer.connect();

    const topic = process.env.KAFKA_RESOLVED_TOPIC ?? 'orqentra.pipeline.resolved';
    await this.consumer.subscribe({ topics: [topic], fromBeginning: false });

    this.logger.log(`Kafka consumer subscribed to ${topic}`);

    await this.consumer.run({
      eachMessage: async ({ topic: t, message }) => {
        await this.handleMessage(t, message);
      },
    });
  }

  async onModuleDestroy(): Promise<void> {
    await this.consumer.disconnect();
  }

  private async handleMessage(topic: string, message: KafkaMessage): Promise<void> {
    const requestId =
      message.headers?.request_id?.toString() ?? crypto.randomUUID();

    let parsed: unknown;
    try {
      parsed = JSON.parse(message.value?.toString() ?? '{}');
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

    await this.classificationService.classify(parsed, requestId);
  }
}

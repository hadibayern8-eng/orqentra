import { Injectable, Logger, OnModuleInit, OnModuleDestroy } from '@nestjs/common';
import { Kafka, Consumer } from 'kafkajs';
import { StoreService } from '../store/store.service';
import { AnomalyEvent } from '../store/interfaces/anomaly-event.interface';

@Injectable()
export class AnomaliesConsumer implements OnModuleInit, OnModuleDestroy {
  private readonly logger = new Logger(AnomaliesConsumer.name);
  private consumer!: Consumer;

  private readonly topic: string;
  private readonly brokers: string[];

  constructor(private readonly storeService: StoreService) {
    this.topic = process.env.KAFKA_ANOMALIES_TOPIC ?? 'orqentra.ai.anomalies';
    this.brokers = (process.env.KAFKA_BROKERS ?? 'localhost:9092').split(',');
  }

  async onModuleInit(): Promise<void> {
    const kafka = new Kafka({
      clientId: `${process.env.KAFKA_CLIENT_ID ?? 'orqentra-store'}-anomalies`,
      brokers: this.brokers,
    });

    this.consumer = kafka.consumer({
      groupId: `${process.env.KAFKA_CONSUMER_GROUP ?? 'orqentra-store'}-anomalies`,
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
            JSON.stringify({ msg: 'Failed to parse anomaly event JSON', topic, partition, offset: message.offset }),
          );
          return;
        }

        const anomaly = parsed as AnomalyEvent;
        const offsetToCommit = (BigInt(message.offset) + 1n).toString();
        const commitFn = () =>
          this.consumer.commitOffsets([{ topic, partition, offset: offsetToCommit }]);

        this.storeService.receiveAnomaly(anomaly.event_id, anomaly.organization_id, anomaly, commitFn);

        this.logger.debug(
          JSON.stringify({
            msg: 'Anomaly event received',
            event_id: anomaly.event_id,
            organization_id: anomaly.organization_id,
            final_severity: anomaly.final_severity,
            anomaly_score: anomaly.anomaly_score,
            partition,
            offset: message.offset,
          }),
        );
      },
    });

    this.logger.log(`AnomaliesConsumer subscribed to ${this.topic}`);
  }

  async onModuleDestroy(): Promise<void> {
    await this.consumer?.disconnect();
  }
}

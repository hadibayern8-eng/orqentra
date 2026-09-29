import { Injectable, Logger, OnModuleInit, OnModuleDestroy } from '@nestjs/common';
import { Kafka, Consumer } from 'kafkajs';
import { StoreService } from '../store/store.service';
import { AnomalyEvent } from '../store/interfaces/anomaly-event.interface';
import { PartitionCommitTracker, SourceHandle } from '../store/partition-commit-tracker';

@Injectable()
export class AnomaliesConsumer implements OnModuleInit, OnModuleDestroy {
  private readonly logger = new Logger(AnomaliesConsumer.name);
  private consumer!: Consumer;
  private tracker!: PartitionCommitTracker;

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

    // Same contiguous per-partition watermark as the normalized stream, fenced by assignment epoch.
    this.tracker = new PartitionCommitTracker('anomalies', (topic, partition, offset) =>
      this.consumer.commitOffsets([{ topic, partition, offset }]),
    );
    const { GROUP_JOIN, REBALANCING, STOP, CRASH, DISCONNECT } = this.consumer.events;
    this.consumer.on(GROUP_JOIN, (e) => this.tracker.onAssigned(e.payload.memberAssignment));
    for (const ev of [REBALANCING, STOP, CRASH, DISCONNECT] as const) {
      this.consumer.on(ev, () => this.tracker.invalidate());
    }
    this.storeService.registerCommitTracker(this.tracker);

    await this.consumer.connect();
    await this.consumer.subscribe({ topic: this.topic, fromBeginning: false });

    await this.consumer.run({
      autoCommit: false,
      eachMessage: async ({ topic, partition, message, heartbeat }) => {
        await heartbeat();
        const handle = this.tracker.register(topic, partition, message.offset);
        if (!message.value) {
          this.skip(handle); // deliberate skip (existing policy)
          return;
        }

        let parsed: unknown;
        try {
          parsed = JSON.parse(message.value.toString()) as unknown;
        } catch {
          this.logger.warn(
            JSON.stringify({ msg: 'Failed to parse anomaly event JSON', topic, partition, offset: message.offset }),
          );
          this.skip(handle); // deliberate skip (existing policy; DLQ is separate debt)
          return;
        }

        const anomaly = parsed as AnomalyEvent;
        if (typeof anomaly?.event_id !== 'string' || anomaly.event_id.length === 0) {
          this.logger.warn(
            JSON.stringify({ msg: 'Anomaly without event_id skipped', topic, partition, offset: message.offset }),
          );
          this.skip(handle);
          return;
        }

        this.storeService.receiveAnomaly(anomaly.event_id, anomaly.organization_id, anomaly, handle);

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

  private skip(handle: SourceHandle): void {
    handle.sink.complete(handle);
  }

  async onModuleDestroy(): Promise<void> {
    await this.consumer?.disconnect();
  }
}

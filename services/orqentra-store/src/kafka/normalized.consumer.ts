import { Injectable, Logger, OnModuleInit, OnModuleDestroy } from '@nestjs/common';
import { Kafka, Consumer } from 'kafkajs';
import { StoreService } from '../store/store.service';
import { NormalizedEventShape } from '../store/interfaces/join-entry.interface';
import { PartitionCommitTracker, SourceHandle } from '../store/partition-commit-tracker';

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
  private tracker!: PartitionCommitTracker;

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

    // Offsets are committed ONLY as a per-partition contiguous watermark of records whose rows are
    // durable (or deliberately skipped) - never per record, never in completion order.
    this.tracker = new PartitionCommitTracker('normalized', (topic, partition, offset) =>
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
          this.skip(handle); // deliberate skip (existing policy): an empty record holds no event
          return;
        }

        let parsed: unknown;
        try {
          parsed = JSON.parse(message.value.toString()) as unknown;
        } catch {
          this.logger.warn(
            JSON.stringify({ msg: 'Failed to parse normalized event JSON', topic, partition, offset: message.offset }),
          );
          this.skip(handle); // deliberate skip (existing policy; DLQ is separate debt)
          return;
        }

        const event = parsed as NormalizedEventShape;
        if (typeof event?.event_id !== 'string' || event.event_id.length === 0) {
          this.logger.warn(
            JSON.stringify({ msg: 'Normalized event without event_id skipped', topic, partition, offset: message.offset }),
          );
          this.skip(handle);
          return;
        }

        this.storeService.receiveNormalized(event, handle);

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

  private skip(handle: SourceHandle): void {
    handle.sink.complete(handle);
  }

  async onModuleDestroy(): Promise<void> {
    this.connected = false;
    await this.consumer?.disconnect();
  }
}

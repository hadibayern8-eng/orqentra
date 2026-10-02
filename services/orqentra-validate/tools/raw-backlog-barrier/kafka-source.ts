import type { Admin } from 'kafkajs';
import { RAW_EVENTS_TOPIC_PATTERN } from '../../src/kafka/raw-topics';
import { BarrierError, CapturedState, CurrentState, isCanonicalOffset } from './barrier';

/**
 * The barrier's ONLY Kafka reads, through a KafkaJS admin client: the cluster id, the raw topics, each raw partition's
 * log-start / log-end offsets, and the validate group's committed offsets. Read-only — no produce, no consume, no
 * offset commit, no topic change. Every offset is kept as the decimal string KafkaJS returns and checked for canonical
 * form here; it is never converted to a Number.
 */

/** The raw topics validate subscribes to, sorted. */
async function rawTopics(admin: Admin): Promise<string[]> {
  return (await admin.listTopics()).filter((t) => RAW_EVENTS_TOPIC_PATTERN.test(t)).sort();
}

async function partitionOffsets(admin: Admin, topics: string[]) {
  const out: Array<{ topic: string; partition: number; high: string; low: string }> = [];
  for (const topic of topics) {
    for (const p of await admin.fetchTopicOffsets(topic)) {
      if (!isCanonicalOffset(p.high) || !isCanonicalOffset(p.low)) throw new BarrierError('offset_not_canonical', `${topic}/${p.partition}`);
      out.push({ topic, partition: p.partition, high: p.high, low: p.low });
    }
  }
  return out;
}

export async function readCapturedState(admin: Admin): Promise<CapturedState> {
  const { clusterId } = await admin.describeCluster();
  return { clusterId, partitions: await partitionOffsets(admin, await rawTopics(admin)) };
}

export async function readCurrentState(admin: Admin, groupId: string): Promise<CurrentState> {
  const { clusterId } = await admin.describeCluster();
  const topics = await rawTopics(admin);
  const partitions = (await partitionOffsets(admin, topics)).map(({ topic, partition }) => ({ topic, partition }));
  const committed: Array<{ topic: string; partition: number; offset: string | null }> = [];
  if (topics.length > 0) {
    for (const t of await admin.fetchOffsets({ groupId, topics })) {
      for (const p of t.partitions) {
        // KafkaJS reports "no committed offset" as '-1'. It is carried as null, never as a number.
        committed.push({ topic: t.topic, partition: p.partition, offset: p.offset === '-1' ? null : p.offset });
      }
    }
  }
  return { clusterId, partitions, committed };
}

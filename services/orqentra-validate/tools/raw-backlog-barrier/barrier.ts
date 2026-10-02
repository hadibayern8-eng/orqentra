import { createHash } from 'node:crypto';
import { RAW_EVENTS_TOPIC_PATTERN } from '../../src/kafka/raw-topics';

/**
 * RUNTIME EVENT-TYPE H1c-F5 — THE PRE-F4 RAW-BACKLOG BARRIER (pure core: no Kafka, no file system, no clock).
 *
 * WHY. F5 validate requires the raw-hop `event_type_fence_generation` header. A raw record produced BEFORE F4 ingest
 * became authoritative has none, and F5 validate refuses it structurally (ENVELOPE_HEADER_MISSING) — by design: there
 * is no "missing fence means generation 1" and no "missing fence means the current declaration". So F5 validate may
 * only be activated once every unfenced record has been fully processed by the PRE-F5 validate.
 *
 * THE PROOF. At the F4 cutover — legacy (unfenced) ingest QUIESCED, before F4 ingest produces — the log-end offset of
 * every raw partition is captured: the per-partition BARRIER. Every unfenced record is then below its partition's
 * barrier. The pre-F5 validate keeps consuming. F5 may activate only when the validate consumer group's COMMITTED next
 * offset is >= the barrier on every partition.
 *
 * WHY A COMMITTED OFFSET PROVES PROCESSING (audited for KafkaJS 2.2.4, the version validate runs): validate consumes
 * with `eachMessage`, default autoCommit and partitionsConsumedConcurrently = 1, so a partition is processed strictly
 * in order. KafkaJS resolves a record's offset ONLY after eachMessage resolves, and commits only resolved offsets
 * (runner.js processEachMessage → resolveOffset → commitOffsetsIfNecessary / autoCommitOffsets). If eachMessage throws,
 * that record's offset is not resolved, the batch stops and the record is redelivered. validate's eachMessage resolves
 * only after the record's validated publish or DLQ publish is durable (E3 delivery integrity). Therefore a committed
 * next offset N on a partition means every record below N completed validate processing.
 *
 * A partition that held NO retained record below its barrier at capture (log-start offset == barrier) has nothing to
 * drain: no unfenced record exists there to reach F5. It needs no committed offset. Every other partition MUST have a
 * committed offset, and it must be >= the barrier. Timestamps are recorded as metadata only; they prove nothing.
 *
 * OFFSETS ARE EXACT. Every offset is a canonical decimal string and every comparison is BigInt — never a JavaScript
 * Number, which loses precision above 2^53.
 */

export const BARRIER_ARTIFACT_KIND = 'orqentra-validate-raw-backlog-barrier' as const;
export const BARRIER_ARTIFACT_VERSION = 1 as const;
/** The raw topic pattern validate subscribes to, as text — recorded in, and required of, every artifact. */
export const RAW_TOPIC_PATTERN_SOURCE = RAW_EVENTS_TOPIC_PATTERN.source;

/** A Kafka offset: a canonical non-negative decimal, at most Kafka's int64 maximum. */
const OFFSET = /^(0|[1-9][0-9]{0,18})$/;
const INT64_MAX = 9223372036854775807n;
/** A Kafka partition id: a non-negative int32. */
const MAX_PARTITION = 2147483647;
/** KRaft / ZooKeeper cluster ids: base64url-ish tokens. Anything else is not a cluster id. */
const CLUSTER_ID = /^[A-Za-z0-9_-]{1,64}$/;
/** Kafka's legal topic characters. */
const TOPIC = /^[A-Za-z0-9._-]{1,249}$/;
const GROUP = /^[A-Za-z0-9._-]{1,255}$/;
const ISO_UTC_MS = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/;
const SHA256_HEX = /^[0-9a-f]{64}$/;

export function isCanonicalOffset(value: unknown): value is string {
  return typeof value === 'string' && OFFSET.test(value) && BigInt(value) <= INT64_MAX;
}

export interface BarrierPartition {
  readonly topic: string;
  readonly partition: number;
  /** The partition's log-end offset at capture: every record that existed then is below it. */
  readonly barrier_offset: string;
  /** The partition's log-start offset at capture: records below it were already gone (retention). */
  readonly log_start_offset: string;
}

export interface BarrierArtifact {
  readonly kind: typeof BARRIER_ARTIFACT_KIND;
  readonly version: typeof BARRIER_ARTIFACT_VERSION;
  readonly cluster_id: string;
  readonly topic_pattern: string;
  readonly consumer_group: string;
  /** Creation metadata only — never part of the proof. */
  readonly captured_at: string;
  readonly partitions: readonly BarrierPartition[];
  /** SHA-256 of the canonical serialization of every other field: detects corruption and hand edits. */
  readonly integrity_sha256: string;
}

/** What a capture reads from the cluster. */
export interface CapturedState {
  readonly clusterId: string;
  readonly partitions: ReadonlyArray<{ topic: string; partition: number; high: string; low: string }>;
}

/** What a verification reads from the cluster. `committed` is null when the group has no committed offset. */
export interface CurrentState {
  readonly clusterId: string;
  readonly partitions: ReadonlyArray<{ topic: string; partition: number }>;
  readonly committed: ReadonlyArray<{ topic: string; partition: number; offset: string | null }>;
}

/** Every closed refusal. A refusal names a reason and, where useful, a topic/partition — never anything secret. */
export type BarrierRefusal =
  | 'artifact_unreadable'
  | 'artifact_corrupt'
  | 'artifact_integrity_mismatch'
  | 'cluster_mismatch'
  | 'group_mismatch'
  | 'topic_pattern_mismatch'
  | 'no_raw_partitions'
  | 'partition_set_changed'
  | 'offset_not_canonical'
  | 'group_offset_missing'
  | 'group_offset_below_barrier';

export class BarrierError extends Error {
  constructor(readonly reason: BarrierRefusal, readonly where?: string) {
    super(where ? `${reason} ${where}` : reason);
    this.name = 'BarrierError';
  }
}

export type BarrierVerdict =
  | { readonly drained: true; readonly partitions: number; readonly vacuous: number }
  | { readonly drained: false; readonly reason: BarrierRefusal; readonly where?: string };

const key = (topic: string, partition: number) => `${topic}/${partition}`;
const byTopicPartition = (a: { topic: string; partition: number }, b: { topic: string; partition: number }) =>
  a.topic < b.topic ? -1 : a.topic > b.topic ? 1 : a.partition - b.partition;

/** The canonical bytes the integrity hash covers: fixed key order, partitions sorted, no whitespace. */
function canonicalBody(a: Omit<BarrierArtifact, 'integrity_sha256'>): string {
  return JSON.stringify({
    kind: a.kind,
    version: a.version,
    cluster_id: a.cluster_id,
    topic_pattern: a.topic_pattern,
    consumer_group: a.consumer_group,
    captured_at: a.captured_at,
    partitions: [...a.partitions].sort(byTopicPartition).map((p) => ({
      topic: p.topic,
      partition: p.partition,
      barrier_offset: p.barrier_offset,
      log_start_offset: p.log_start_offset,
    })),
  });
}

const sha256 = (text: string) => createHash('sha256').update(text, 'utf8').digest('hex');

function assertPartitionIdentity(topic: unknown, partition: unknown): asserts topic is string {
  if (typeof topic !== 'string' || !TOPIC.test(topic) || !RAW_EVENTS_TOPIC_PATTERN.test(topic)) {
    throw new BarrierError('artifact_corrupt', 'partition topic');
  }
  if (typeof partition !== 'number' || !Number.isInteger(partition) || partition < 0 || partition > MAX_PARTITION) {
    throw new BarrierError('artifact_corrupt', 'partition id');
  }
}

/**
 * Builds the artifact from what a capture read. Refuses (throws) on anything that is not exact: a non-canonical offset,
 * a log-start above the log-end, a duplicate partition, a non-raw topic, or NO raw partition at all.
 */
export function buildBarrierArtifact(state: CapturedState, consumerGroup: string, capturedAt: Date): BarrierArtifact {
  if (typeof state.clusterId !== 'string' || !CLUSTER_ID.test(state.clusterId)) throw new BarrierError('artifact_corrupt', 'cluster id');
  if (!GROUP.test(consumerGroup)) throw new BarrierError('artifact_corrupt', 'consumer group');
  if (state.partitions.length === 0) throw new BarrierError('no_raw_partitions');
  const seen = new Set<string>();
  const partitions = state.partitions.map((p) => {
    assertPartitionIdentity(p.topic, p.partition);
    if (!isCanonicalOffset(p.high) || !isCanonicalOffset(p.low)) throw new BarrierError('offset_not_canonical', key(p.topic, p.partition));
    if (BigInt(p.low) > BigInt(p.high)) throw new BarrierError('offset_not_canonical', key(p.topic, p.partition));
    if (seen.has(key(p.topic, p.partition))) throw new BarrierError('artifact_corrupt', `duplicate ${key(p.topic, p.partition)}`);
    seen.add(key(p.topic, p.partition));
    return Object.freeze({ topic: p.topic, partition: p.partition, barrier_offset: p.high, log_start_offset: p.low });
  });
  const body = {
    kind: BARRIER_ARTIFACT_KIND,
    version: BARRIER_ARTIFACT_VERSION,
    cluster_id: state.clusterId,
    topic_pattern: RAW_TOPIC_PATTERN_SOURCE,
    consumer_group: consumerGroup,
    captured_at: capturedAt.toISOString(),
    partitions: Object.freeze(partitions.sort(byTopicPartition)),
  } as const;
  return Object.freeze({ ...body, integrity_sha256: sha256(canonicalBody(body)) });
}

/** The artifact file text: canonical body fields plus the hash, pretty-printed for an operator to read. */
export function serializeBarrierArtifact(artifact: BarrierArtifact): string {
  return `${JSON.stringify({ ...JSON.parse(canonicalBody(artifact)), integrity_sha256: artifact.integrity_sha256 }, null, 2)}\n`;
}

const ARTIFACT_KEYS = ['captured_at', 'cluster_id', 'consumer_group', 'integrity_sha256', 'kind', 'partitions', 'topic_pattern', 'version'];
const PARTITION_KEYS = ['barrier_offset', 'log_start_offset', 'partition', 'topic'];

/**
 * Parses an artifact STRICTLY. Exactly the known keys, exact types, canonical offsets, sorted unique raw partitions,
 * and an integrity hash that matches the canonical body. Anything else throws a closed BarrierError.
 */
export function parseBarrierArtifact(text: string): BarrierArtifact {
  let raw: unknown;
  try {
    raw = JSON.parse(text);
  } catch {
    throw new BarrierError('artifact_corrupt', 'not JSON');
  }
  if (typeof raw !== 'object' || raw === null || Array.isArray(raw)) throw new BarrierError('artifact_corrupt', 'not an object');
  const a = raw as Record<string, unknown>;
  if (Object.keys(a).sort().join(',') !== ARTIFACT_KEYS.join(',')) throw new BarrierError('artifact_corrupt', 'fields');
  if (a.kind !== BARRIER_ARTIFACT_KIND || a.version !== BARRIER_ARTIFACT_VERSION) throw new BarrierError('artifact_corrupt', 'kind/version');
  if (typeof a.cluster_id !== 'string' || !CLUSTER_ID.test(a.cluster_id)) throw new BarrierError('artifact_corrupt', 'cluster id');
  if (typeof a.topic_pattern !== 'string') throw new BarrierError('artifact_corrupt', 'topic pattern');
  if (typeof a.consumer_group !== 'string' || !GROUP.test(a.consumer_group)) throw new BarrierError('artifact_corrupt', 'consumer group');
  if (typeof a.captured_at !== 'string' || !ISO_UTC_MS.test(a.captured_at)) throw new BarrierError('artifact_corrupt', 'captured_at');
  if (typeof a.integrity_sha256 !== 'string' || !SHA256_HEX.test(a.integrity_sha256)) throw new BarrierError('artifact_corrupt', 'integrity');
  if (!Array.isArray(a.partitions) || a.partitions.length === 0) throw new BarrierError('artifact_corrupt', 'partitions');

  const partitions: BarrierPartition[] = [];
  for (const entry of a.partitions as unknown[]) {
    if (typeof entry !== 'object' || entry === null || Array.isArray(entry)) throw new BarrierError('artifact_corrupt', 'partition entry');
    const p = entry as Record<string, unknown>;
    if (Object.keys(p).sort().join(',') !== PARTITION_KEYS.join(',')) throw new BarrierError('artifact_corrupt', 'partition fields');
    assertPartitionIdentity(p.topic, p.partition);
    if (!isCanonicalOffset(p.barrier_offset) || !isCanonicalOffset(p.log_start_offset)) {
      throw new BarrierError('artifact_corrupt', `offset ${key(p.topic, p.partition as number)}`);
    }
    if (BigInt(p.log_start_offset) > BigInt(p.barrier_offset)) throw new BarrierError('artifact_corrupt', `offset ${key(p.topic, p.partition as number)}`);
    partitions.push({ topic: p.topic, partition: p.partition as number, barrier_offset: p.barrier_offset, log_start_offset: p.log_start_offset });
  }
  const keys = partitions.map((p) => key(p.topic, p.partition));
  const sorted = [...partitions].sort(byTopicPartition).map((p) => key(p.topic, p.partition));
  if (new Set(keys).size !== keys.length || keys.join('|') !== sorted.join('|')) throw new BarrierError('artifact_corrupt', 'partition order');

  const artifact = Object.freeze({
    kind: BARRIER_ARTIFACT_KIND,
    version: BARRIER_ARTIFACT_VERSION,
    cluster_id: a.cluster_id,
    topic_pattern: a.topic_pattern,
    consumer_group: a.consumer_group,
    captured_at: a.captured_at,
    partitions: Object.freeze(partitions.map((p) => Object.freeze(p))),
    integrity_sha256: a.integrity_sha256,
  });
  if (sha256(canonicalBody(artifact)) !== artifact.integrity_sha256) throw new BarrierError('artifact_integrity_mismatch');
  return artifact;
}

/**
 * THE GATE. Compares a parsed artifact with the cluster as it is now. Pure and total: every input yields a verdict;
 * the first failed property decides. There is no partial success and no override.
 */
export function verifyBarrier(artifact: BarrierArtifact, expectedGroup: string, current: CurrentState): BarrierVerdict {
  const refuse = (reason: BarrierRefusal, where?: string): BarrierVerdict =>
    Object.freeze(where === undefined ? { drained: false as const, reason } : { drained: false as const, reason, where });

  // 1. The artifact describes THIS cluster, THIS topic family and THIS consumer group.
  if (current.clusterId !== artifact.cluster_id) return refuse('cluster_mismatch');
  if (artifact.topic_pattern !== RAW_TOPIC_PATTERN_SOURCE) return refuse('topic_pattern_mismatch');
  if (artifact.consumer_group !== expectedGroup) return refuse('group_mismatch');

  // 2. The raw partition set is EXACTLY the captured one: a new topic or partition could hold records the barrier
  //    never measured, and a vanished one cannot be proved.
  const now = [...current.partitions].sort(byTopicPartition).map((p) => key(p.topic, p.partition));
  const then = artifact.partitions.map((p) => key(p.topic, p.partition));
  if (now.length === 0) return refuse('no_raw_partitions');
  if (now.join('|') !== then.join('|')) {
    const added = now.find((k) => !then.includes(k));
    const removed = then.find((k) => !now.includes(k));
    return refuse('partition_set_changed', added ?? removed);
  }

  // 3. Every partition is drained past its barrier — exactly, in BigInt.
  const committed = new Map(current.committed.map((c) => [key(c.topic, c.partition), c.offset]));
  let vacuous = 0;
  for (const p of artifact.partitions) {
    const where = key(p.topic, p.partition);
    const offset = committed.get(where);
    const barrier = BigInt(p.barrier_offset);
    if (offset === undefined || offset === null || offset === '-1') {
      if (BigInt(p.log_start_offset) === barrier) {
        vacuous += 1; // nothing was retained below the barrier: nothing unfenced can reach F5 here
        continue;
      }
      return refuse('group_offset_missing', where);
    }
    if (!isCanonicalOffset(offset)) return refuse('offset_not_canonical', where);
    if (BigInt(offset) < barrier) return refuse('group_offset_below_barrier', where);
  }
  return Object.freeze({ drained: true as const, partitions: artifact.partitions.length, vacuous });
}

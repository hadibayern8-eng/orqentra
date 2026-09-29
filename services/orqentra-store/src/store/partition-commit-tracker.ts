import { Logger } from '@nestjs/common';

/**
 * The source position of ONE consumed Kafka record, captured when the record is received.
 *
 * `epoch` is the assignment generation the record was registered under. Completing a handle mutates
 * tracker state only while that epoch is still current, so a completion that arrives after a
 * rebalance can never mark or commit anything in the new assignment.
 */
export interface SourceHandle {
  readonly topic: string;
  readonly partition: number;
  readonly offset: string;
  readonly epoch: number;
  readonly sink: HandleSink;
}

export interface HandleSink {
  complete(handle: SourceHandle): void;
}

/** Commits one partition position. Must be the consumer's own `commitOffsets`. */
export type CommitFn = (topic: string, partition: number, offset: string) => Promise<void>;

/** No current assignment for the partition: the handle can never complete anything. */
export const STALE_EPOCH = -1;

interface PartitionState {
  readonly topic: string;
  readonly partition: number;
  readonly epoch: number;
  /** Registered offsets, ascending. Only records actually delivered appear here. */
  offsets: bigint[];
  /** Lowest offset registered in this epoch: a commit must move PAST it to be progress. */
  floor: bigint | null;
  done: Set<bigint>;
  /** Last position Kafka CONFIRMED for this partition in this epoch; null until the first commit. */
  committedTo: bigint | null;
  commitInFlight: boolean;
}

/**
 * Per-partition CONTIGUOUS commit watermark for one Kafka consumer (Platform Pipeline Hardening).
 *
 * Kafka stores one committed position per partition, and committing N means "everything below N is
 * done". Completion order is therefore irrelevant: this tracker commits a position only across a
 * contiguous run of registered records that are DONE - durably persisted, or covered by an approved
 * deliberate skip. A later record that finishes first can never carry the commit past an earlier one
 * that is still pending, failed, or waiting in the join window.
 *
 *  - The watermark is the lowest registered offset that is not DONE, or, when every registered record
 *    is DONE, the highest registered offset + 1. Offsets that were never delivered (compaction,
 *    transaction markers) are not records and create no gap. No start offset is assumed: the first
 *    record delivered after an assignment anchors the list.
 *  - GROUP_JOIN starts a new epoch with fresh state for exactly the assigned partitions. REBALANCING,
 *    STOP, CRASH and DISCONNECT invalidate every partition. Handles carry the epoch they were
 *    registered under, and only current-epoch handles mutate state.
 *  - At most one commit is in flight per partition, always for the latest watermark. A failed commit
 *    keeps every DONE state; the next advancement or tick retries the then-latest watermark.
 *  - The fence check and the `commit` call happen in the same synchronous turn: nothing can change
 *    the epoch between them.
 *
 * Residual, loss-safe: kafkajs retries a rejected commit internally and re-reads the member's
 * generation for each retry, so a retry can land after a rebalance. It can only carry a watermark
 * this tracker computed from records that were already persisted, so it can move a partition to a
 * position whose records are durable (safe) or backwards (replay), never past unpersisted data.
 */
export class PartitionCommitTracker implements HandleSink {
  private readonly logger = new Logger(PartitionCommitTracker.name);
  private epoch = 0;
  private readonly partitions = new Map<string, PartitionState>();

  constructor(
    private readonly name: string,
    private readonly commit: CommitFn,
  ) {}

  currentEpoch(): number {
    return this.epoch;
  }

  /** GROUP_JOIN: a new epoch, and fresh state for exactly the partitions in the new assignment. */
  onAssigned(memberAssignment: Record<string, number[]>): void {
    this.epoch++;
    this.partitions.clear();
    for (const [topic, partitions] of Object.entries(memberAssignment ?? {})) {
      for (const partition of partitions) {
        this.partitions.set(key(topic, partition), {
          topic, partition, epoch: this.epoch, offsets: [], floor: null, done: new Set(), committedTo: null, commitInFlight: false,
        });
      }
    }
  }

  /** REBALANCING / STOP / CRASH / DISCONNECT: nothing registered before this point may complete. */
  invalidate(): void {
    this.epoch++;
    this.partitions.clear();
  }

  register(topic: string, partition: number, offset: string): SourceHandle {
    const state = this.partitions.get(key(topic, partition));
    if (!state || state.epoch !== this.epoch) {
      // Delivered outside a current assignment. It is still processed, but its completion is inert:
      // Kafka redelivers it to whoever owns the partition now.
      return { topic, partition, offset, epoch: STALE_EPOCH, sink: this };
    }
    const o = BigInt(offset);
    const handle: SourceHandle = { topic, partition, offset, epoch: state.epoch, sink: this };
    if (state.committedTo !== null && o < state.committedTo) {
      return handle; // already covered by a confirmed commit: completing it changes nothing
    }
    if (state.done.has(o) || includes(state.offsets, o)) {
      return handle; // re-seen in this epoch: the same record, the same slot
    }
    insertSorted(state.offsets, o);
    if (state.floor === null || o < state.floor) state.floor = o;
    return handle;
  }

  complete(handle: SourceHandle): void {
    const state = this.partitions.get(key(handle.topic, handle.partition));
    if (!state || handle.epoch === STALE_EPOCH || state.epoch !== handle.epoch || state.epoch !== this.epoch) {
      return; // stale: marks nothing, commits nothing
    }
    const o = BigInt(handle.offset);
    if (includes(state.offsets, o)) state.done.add(o);
    this.tryCommit(state);
  }

  /** Retries any partition whose confirmed position is behind its watermark (called from a tick). */
  flushCommits(): void {
    for (const state of this.partitions.values()) this.tryCommit(state);
  }

  /** The position the partition may be committed to now, or null if nothing is registered. */
  watermark(topic: string, partition: number): string | null {
    const state = this.partitions.get(key(topic, partition));
    const w = state ? watermarkOf(state) : null;
    return w === null ? null : w.toString();
  }

  committedTo(topic: string, partition: number): string | null {
    const c = this.partitions.get(key(topic, partition))?.committedTo;
    return c === null || c === undefined ? null : c.toString();
  }

  private tryCommit(state: PartitionState): void {
    if (state.commitInFlight) return;
    const target = watermarkOf(state);
    // Commit only real progress: past the first record of this epoch, and past the confirmed position.
    if (target === null || state.floor === null || target <= state.floor) return;
    if (state.committedTo !== null && target <= state.committedTo) return;

    // FENCE and CALL in one synchronous turn: nothing can change the epoch in between.
    if (this.partitions.get(key(state.topic, state.partition)) !== state || state.epoch !== this.epoch) return;
    state.commitInFlight = true;
    let attempt: Promise<void>;
    try {
      attempt = this.commit(state.topic, state.partition, target.toString());
    } catch (e) {
      attempt = Promise.reject(e);
    }

    attempt.then(
      () => {
        state.committedTo = target;
        prune(state, target);
      },
      (err: unknown) => {
        // Kept: every DONE state and the old confirmed position. Replay is possible, loss is not.
        this.logger.warn(JSON.stringify({
          msg: 'Kafka offset commit failed; will retry the latest watermark',
          consumer: this.name, topic: state.topic, partition: state.partition, error: String(err),
        }));
      },
    ).finally(() => {
      state.commitInFlight = false;
      // A newer watermark may have formed while this commit was in flight; it supersedes.
      if (this.partitions.get(key(state.topic, state.partition)) === state && state.epoch === this.epoch) {
        const next = watermarkOf(state);
        if (next !== null && (state.committedTo === null || next > state.committedTo) && next !== target) {
          this.tryCommit(state);
        }
      }
    });
  }
}

function key(topic: string, partition: number): string {
  return `${topic}\u0000${partition}`;
}

function watermarkOf(state: PartitionState): bigint | null {
  if (state.offsets.length === 0) return state.committedTo; // everything registered is confirmed (or nothing yet)
  for (const o of state.offsets) {
    if (!state.done.has(o)) return o;
  }
  return state.offsets[state.offsets.length - 1] + 1n;
}

function prune(state: PartitionState, below: bigint): void {
  let i = 0;
  while (i < state.offsets.length && state.offsets[i] < below) {
    state.done.delete(state.offsets[i]);
    i++;
  }
  if (i > 0) state.offsets.splice(0, i);
}

function includes(sorted: bigint[], o: bigint): boolean {
  let lo = 0, hi = sorted.length - 1;
  while (lo <= hi) {
    const mid = (lo + hi) >> 1;
    if (sorted[mid] === o) return true;
    if (sorted[mid] < o) lo = mid + 1; else hi = mid - 1;
  }
  return false;
}

function insertSorted(sorted: bigint[], o: bigint): void {
  if (sorted.length === 0 || sorted[sorted.length - 1] < o) {
    sorted.push(o);
    return;
  }
  let lo = 0, hi = sorted.length;
  while (lo < hi) {
    const mid = (lo + hi) >> 1;
    if (sorted[mid] < o) lo = mid + 1; else hi = mid;
  }
  sorted.splice(lo, 0, o);
}

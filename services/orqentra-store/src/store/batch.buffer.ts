import { Logger } from '@nestjs/common';

export type FlushCallback<T> = (items: T[]) => Promise<void>;

export type BatchBufferState = 'IDLE' | 'PENDING' | 'FLUSHING' | 'RETRY_WAIT';

export interface BatchBufferOptions {
  /** First retry delay after a failed write. */
  initialRetryMs?: number;
  /** Retry delay cap; retries continue indefinitely at this cap. */
  maxRetryMs?: number;
}

/**
 * Durable-handoff batch queue (Platform Pipeline Hardening - store delivery integrity).
 *
 *   IDLE        nothing queued
 *   PENDING     rows queued, no write in flight
 *   FLUSHING    exactly ONE snapshot (the head of the queue, at most maxSize rows) is being written
 *   RETRY_WAIT  the last write of that snapshot failed; one timer will retry the SAME snapshot
 *
 * A snapshot is never removed from the queue before its write succeeds. On success exactly that
 * snapshot is removed and the next one starts at once; on failure - including an ambiguous one, which
 * may have been written - nothing is removed and the same snapshot is retried with exponential backoff
 * (initialRetryMs doubling to maxRetryMs), indefinitely. A snapshot that keeps failing therefore stalls
 * persistence visibly rather than disappearing: silent discard is not an option here, and there is
 * deliberately no size ceiling that drops rows (memory can grow during a long outage; backpressure is
 * separate work).
 *
 * Rows added while a snapshot is in flight queue behind it. Timer and size triggers are no-ops unless
 * the buffer is PENDING, so flushes never overlap. No returned or internal promise can reject.
 */
export class BatchBuffer<T> {
  private readonly logger = new Logger(BatchBuffer.name);
  private readonly items: T[] = [];
  private snapshot: T[] | null = null;          // retained head, in flight or awaiting retry
  private inFlight: Promise<void> | null = null;
  private retryTimer: ReturnType<typeof setTimeout> | null = null;
  private readonly initialRetryMs: number;
  private readonly maxRetryMs: number;
  private retryDelayMs: number;
  private stopped = false;

  constructor(
    private readonly maxSize: number,
    private readonly onFlush: FlushCallback<T>,
    options: BatchBufferOptions = {},
  ) {
    this.initialRetryMs = options.initialRetryMs ?? 200;
    this.maxRetryMs = options.maxRetryMs ?? 30_000;
    this.retryDelayMs = this.initialRetryMs;
  }

  get state(): BatchBufferState {
    if (this.inFlight) return 'FLUSHING';
    if (this.retryTimer || (this.snapshot && !this.stopped)) return 'RETRY_WAIT';
    return this.items.length > 0 ? 'PENDING' : 'IDLE';
  }

  add(item: T): void {
    this.items.push(item);
    if (this.items.length >= this.maxSize) this.trigger();
  }

  /**
   * Starts a write if the buffer is PENDING; otherwise a no-op. Resolves when the attempt that is in
   * flight after this call settles. Never rejects.
   */
  flush(): Promise<void> {
    this.trigger();
    return this.inFlight ?? Promise.resolve();
  }

  /** Rows not yet durably written, including a retained snapshot. */
  size(): number {
    return this.items.length;
  }

  /**
   * Shutdown: no new write starts and no retry fires. An in-flight write is awaited (bounded by the
   * writer's own request timeout); its outcome is handled normally. Rows still queued are NOT
   * discarded conceptually - they were never marked done, so they are replayed after restart.
   */
  async stop(): Promise<void> {
    this.stopped = true;
    if (this.retryTimer) {
      clearTimeout(this.retryTimer);
      this.retryTimer = null;
    }
    if (this.inFlight) await this.inFlight;
  }

  private trigger(): void {
    if (this.stopped || this.inFlight || this.retryTimer || this.items.length === 0) return;
    this.start();
  }

  private start(): void {
    // Retry the retained snapshot verbatim; otherwise take the head of the queue WITHOUT removing it.
    const snapshot = this.snapshot ?? this.items.slice(0, this.maxSize);
    this.snapshot = snapshot;
    this.inFlight = Promise.resolve()
      .then(() => this.onFlush(snapshot))
      .then(
        () => {
          // The snapshot is the head of the queue: rows only ever append at the tail.
          this.items.splice(0, snapshot.length);
          this.snapshot = null;
          this.retryDelayMs = this.initialRetryMs;
          this.inFlight = null;
          if (!this.stopped && this.items.length > 0) this.start();
        },
        (err: unknown) => {
          this.inFlight = null;
          this.logger.error(JSON.stringify({
            msg: 'Batch write failed; snapshot retained for retry',
            rows: snapshot.length, retry_in_ms: this.retryDelayMs, error: String(err),
          }));
          if (this.stopped) return;
          const delay = this.retryDelayMs;
          this.retryDelayMs = Math.min(this.retryDelayMs * 2, this.maxRetryMs);
          this.retryTimer = setTimeout(() => {
            this.retryTimer = null;
            if (!this.stopped) this.start();
          }, delay);
        },
      );
  }
}

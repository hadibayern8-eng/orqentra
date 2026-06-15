export type FlushCallback<T> = (items: T[]) => Promise<void>;

/**
 * Accumulates items and flushes when maxSize is reached (immediate) or when
 * flush() is called externally (time-based cadence driven by StoreService interval).
 *
 * maxAgeMs > 0 enables an internal timer as a fallback; passing 0 disables it
 * so the caller owns the time-based trigger exclusively.
 */
export class BatchBuffer<T> {
  private items: T[] = [];
  private timer: ReturnType<typeof setTimeout> | null = null;

  constructor(
    private readonly maxSize: number,
    private readonly maxAgeMs: number,
    private readonly onFlush: FlushCallback<T>,
  ) {}

  add(item: T): void {
    this.items.push(item);
    if (this.items.length >= this.maxSize) {
      void this.flush();
    } else if (this.maxAgeMs > 0 && this.timer === null) {
      this.timer = setTimeout(() => void this.flush(), this.maxAgeMs);
    }
  }

  async flush(): Promise<void> {
    if (this.timer !== null) {
      clearTimeout(this.timer);
      this.timer = null;
    }
    if (this.items.length === 0) return;
    const batch = this.items.splice(0);
    await this.onFlush(batch);
  }

  size(): number {
    return this.items.length;
  }
}

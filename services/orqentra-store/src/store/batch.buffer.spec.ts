import { BatchBuffer } from './batch.buffer';

const tick = () => new Promise((r) => setImmediate(r));

/** onFlush whose outcome each test controls; records every snapshot it is handed. */
function controllableFlush() {
  const calls: number[][] = [];
  const pending: Array<{ resolve: () => void; reject: (e: Error) => void }> = [];
  const fn = jest.fn((items: number[]) => {
    calls.push([...items]);
    return new Promise<void>((resolve, reject) => pending.push({ resolve, reject }));
  });
  return { fn, calls, pending };
}

describe('BatchBuffer', () => {
  describe('state machine', () => {
    it('IDLE -> PENDING on add, FLUSHING on flush, IDLE after success', async () => {
      const f = controllableFlush();
      const buf = new BatchBuffer<number>(10, f.fn);
      expect(buf.state).toBe('IDLE');
      buf.add(1);
      expect(buf.state).toBe('PENDING');
      const done = buf.flush();
      await tick();
      expect(buf.state).toBe('FLUSHING');
      f.pending[0].resolve();
      await done;
      expect(buf.state).toBe('IDLE');
      expect(buf.size()).toBe(0);
    });

    it('does not call onFlush when there is nothing queued', async () => {
      const f = controllableFlush();
      const buf = new BatchBuffer<number>(10, f.fn);
      await buf.flush();
      expect(f.fn).not.toHaveBeenCalled();
    });
  });

  describe('success removes exactly the written snapshot', () => {
    it('snapshots at most maxSize rows, removes only those, and continues with the rest at once', async () => {
      const f = controllableFlush();
      const buf = new BatchBuffer<number>(3, f.fn);
      [1, 2].forEach((n) => buf.add(n));
      void buf.flush();
      await tick();
      [3, 4, 5, 6].forEach((n) => buf.add(n)); // arrive behind the in-flight snapshot
      expect(f.calls).toEqual([[1, 2]]);
      expect(buf.size()).toBe(6); // the in-flight snapshot is still retained

      f.pending[0].resolve();
      await tick(); await tick();
      expect(f.calls[1]).toEqual([3, 4, 5]); // next snapshot starts immediately, capped at maxSize
      expect(buf.size()).toBe(4);
      f.pending[1].resolve();
      await tick(); await tick();
      expect(f.calls[2]).toEqual([6]);
      f.pending[2].resolve();
      await tick(); await tick();
      expect(buf.size()).toBe(0);
    });
  });

  describe('failure retains the snapshot and retries THE SAME snapshot', () => {
    it('a failed write removes nothing, and the retry writes the identical rows', async () => {
      const f = controllableFlush();
      const buf = new BatchBuffer<number>(2, f.fn, { initialRetryMs: 20, maxRetryMs: 40 });
      buf.add(1);
      void buf.flush();
      await tick();
      buf.add(2); buf.add(3); // queued behind the in-flight snapshot [1]
      f.pending[0].reject(new Error('ClickHouse down'));
      await tick();
      expect(buf.state).toBe('RETRY_WAIT');
      expect(buf.size()).toBe(3); // nothing removed

      await new Promise((r) => setTimeout(r, 40));
      expect(f.calls[1]).toEqual([1]); // the SAME snapshot, not re-cut to include 2
      f.pending[1].resolve();
      await tick(); await tick();
      expect(f.calls[2]).toEqual([2, 3]);
    });

    it('keeps retrying indefinitely with capped exponential backoff and never drops the rows', async () => {
      const failing = jest.fn().mockRejectedValue(new Error('still down'));
      const buf = new BatchBuffer<number>(10, failing, { initialRetryMs: 5, maxRetryMs: 20 });
      buf.add(7);
      void buf.flush();
      await new Promise((r) => setTimeout(r, 250));
      expect(failing.mock.calls.length).toBeGreaterThanOrEqual(8); // well past any "attempt limit"
      expect(failing.mock.calls.every((c) => c[0].length === 1 && c[0][0] === 7)).toBe(true);
      expect(buf.size()).toBe(1);
      await buf.stop();
    });

    it('resets the backoff after a success', async () => {
      const outcomes = [false, false, true, false, true];
      const times: number[] = [];
      const fn = jest.fn(async () => {
        times.push(Date.now());
        if (!outcomes.shift()) throw new Error('fail');
      });
      const buf = new BatchBuffer<number>(1, fn, { initialRetryMs: 30, maxRetryMs: 1000 });
      buf.add(1);
      void buf.flush();
      await new Promise((r) => setTimeout(r, 150)); // fail, 30, fail, 60, success
      buf.add(2);
      void buf.flush();
      await new Promise((r) => setTimeout(r, 80)); // fail, then retry after 30 (reset), success
      expect(fn).toHaveBeenCalledTimes(5);
      const lastGap = times[4] - times[3];
      expect(lastGap).toBeLessThan(60); // started again from the initial delay, not 120
    });
  });

  describe('never overlaps', () => {
    it('ticks and size triggers during FLUSHING or RETRY_WAIT start nothing', async () => {
      const f = controllableFlush();
      const buf = new BatchBuffer<number>(2, f.fn, { initialRetryMs: 50 });
      buf.add(1); buf.add(2); // size trigger
      await tick();
      buf.add(3); buf.add(4); // size reached again while FLUSHING
      void buf.flush(); void buf.flush();
      await tick();
      expect(f.fn).toHaveBeenCalledTimes(1);
      f.pending[0].reject(new Error('x'));
      await tick();
      void buf.flush(); buf.add(5); buf.add(6);
      await tick();
      expect(f.fn).toHaveBeenCalledTimes(1); // RETRY_WAIT: still only the one attempt
      await buf.stop();
    });
  });

  describe('no unhandled rejection', () => {
    it('a failing SIZE-triggered write does not produce an unhandled promise rejection', async () => {
      const unhandled: unknown[] = [];
      const onUnhandled = (r: unknown) => unhandled.push(r);
      process.on('unhandledRejection', onUnhandled);
      try {
        const buf = new BatchBuffer<number>(1, () => Promise.reject(new Error('boom')), { initialRetryMs: 1000 });
        buf.add(1); // size trigger
        await new Promise((r) => setTimeout(r, 30));
        expect(unhandled).toEqual([]);
        expect(buf.size()).toBe(1);
        await buf.stop();
      } finally {
        process.off('unhandledRejection', onUnhandled);
      }
    });

    it('flush() resolves (never rejects) even when the write fails', async () => {
      const buf = new BatchBuffer<number>(10, () => Promise.reject(new Error('boom')), { initialRetryMs: 1000 });
      buf.add(1);
      await expect(buf.flush()).resolves.toBeUndefined();
      await buf.stop();
    });
  });

  describe('stop()', () => {
    it('awaits the in-flight write, cancels a pending retry, and starts nothing after', async () => {
      const f = controllableFlush();
      const buf = new BatchBuffer<number>(10, f.fn, { initialRetryMs: 20 });
      buf.add(1);
      void buf.flush();
      await tick();
      let stopped = false;
      const stopping = buf.stop().then(() => (stopped = true));
      await tick();
      expect(stopped).toBe(false); // waiting for the in-flight write
      f.pending[0].reject(new Error('fail during shutdown'));
      await stopping;
      await new Promise((r) => setTimeout(r, 60));
      expect(f.fn).toHaveBeenCalledTimes(1); // no retry after stop
      expect(buf.size()).toBe(1); // not discarded: never written, so replayed after restart
      buf.add(2);
      await buf.flush();
      expect(f.fn).toHaveBeenCalledTimes(1);
    });
  });
});

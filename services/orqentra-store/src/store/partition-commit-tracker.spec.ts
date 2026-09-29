import { PartitionCommitTracker, STALE_EPOCH } from './partition-commit-tracker';

const T = 'orqentra.normalized.events';
const settle = () => new Promise((r) => setImmediate(r));

/** A commit function whose calls are recorded and whose outcome each test controls. */
function commits(mode: 'ok' | 'manual' = 'ok') {
  const calls: Array<{ topic: string; partition: number; offset: string }> = [];
  const pending: Array<{ resolve: () => void; reject: (e: Error) => void }> = [];
  const fn = jest.fn((topic: string, partition: number, offset: string) => {
    calls.push({ topic, partition, offset });
    if (mode === 'ok') return Promise.resolve();
    return new Promise<void>((resolve, reject) => pending.push({ resolve, reject }));
  });
  return { fn, calls, pending };
}

function tracker(mode: 'ok' | 'manual' = 'ok', assignment: Record<string, number[]> = { [T]: [0, 1] }) {
  const c = commits(mode);
  const t = new PartitionCommitTracker('test', c.fn);
  t.onAssigned(assignment);
  return { t, c };
}

describe('PartitionCommitTracker', () => {
  describe('initialisation', () => {
    it('anchors on the first offset actually delivered - never assumes 0', async () => {
      const { t, c } = tracker();
      const h = t.register(T, 0, '1000');
      expect(t.watermark(T, 0)).toBe('1000');
      t.complete(h);
      await settle();
      expect(c.calls).toEqual([{ topic: T, partition: 0, offset: '1001' }]);
    });

    it('a partition outside the current assignment yields an inert (stale) handle', async () => {
      const { t, c } = tracker('ok', { [T]: [0] });
      const h = t.register(T, 7, '5');
      expect(h.epoch).toBe(STALE_EPOCH);
      t.complete(h);
      await settle();
      expect(c.fn).not.toHaveBeenCalled();
    });
  });

  describe('contiguous watermark', () => {
    it('commits across a contiguous DONE run only', async () => {
      const { t, c } = tracker();
      const [a, b, d] = ['10', '11', '12'].map((o) => t.register(T, 0, o));
      t.complete(a);
      await settle();
      t.complete(b);
      await settle();
      expect(c.calls.map((x) => x.offset)).toEqual(['11', '12']);
      expect(t.watermark(T, 0)).toBe('12');
      t.complete(d);
      await settle();
      expect(c.calls.map((x) => x.offset)).toEqual(['11', '12', '13']);
    });

    it('a LATER completed record can never carry the commit past an EARLIER pending one', async () => {
      const { t, c } = tracker();
      const early = t.register(T, 0, '5');
      const late1 = t.register(T, 0, '6');
      const late2 = t.register(T, 0, '7');
      t.complete(late2);
      t.complete(late1);
      await settle();
      expect(c.fn).not.toHaveBeenCalled(); // offset 5 is still pending: nothing may be committed
      expect(t.watermark(T, 0)).toBe('5');
      t.complete(early);
      await settle();
      expect(c.calls.map((x) => x.offset)).toEqual(['8']); // then everything at once
    });

    it('integer offsets that were never delivered are not a gap', async () => {
      const { t, c } = tracker();
      const a = t.register(T, 0, '5');
      const b = t.register(T, 0, '9'); // 6-8: compacted or transaction markers
      t.complete(a); t.complete(b);
      await settle();
      expect(c.calls.at(-1)?.offset).toBe('10');
    });

    it('a re-seen offset in the same epoch is the same slot', async () => {
      const { t, c } = tracker();
      const first = t.register(T, 0, '3');
      const again = t.register(T, 0, '3');
      t.register(T, 0, '4');
      t.complete(again);
      await settle();
      expect(c.calls.map((x) => x.offset)).toEqual(['4']);
      t.complete(first); // idempotent
      await settle();
      expect(c.calls.map((x) => x.offset)).toEqual(['4']);
    });

    it('an offset below the confirmed commit is inert', async () => {
      const { t, c } = tracker();
      t.complete(t.register(T, 0, '20'));
      await settle();
      const old = t.register(T, 0, '15');
      t.complete(old);
      await settle();
      expect(c.calls.map((x) => x.offset)).toEqual(['21']);
      expect(t.watermark(T, 0)).toBe('21');
    });

    it('an out-of-order registration is placed by offset, not arrival', async () => {
      const { t, c } = tracker();
      const h9 = t.register(T, 0, '9');
      const h7 = t.register(T, 0, '7');
      t.complete(h9);
      await settle();
      expect(t.watermark(T, 0)).toBe('7');
      expect(c.fn).not.toHaveBeenCalled();
      t.complete(h7);
      await settle();
      expect(c.calls.at(-1)?.offset).toBe('10');
    });

    it('a deliberate skip (complete at receipt) advances like a persisted record', async () => {
      const { t, c } = tracker();
      const bad = t.register(T, 0, '1');
      t.complete(bad);
      await settle();
      expect(c.calls.map((x) => x.offset)).toEqual(['2']);
    });

    it('partitions are independent', async () => {
      const { t, c } = tracker();
      t.register(T, 0, '1'); // pending on partition 0
      t.complete(t.register(T, 1, '40'));
      await settle();
      expect(c.calls).toEqual([{ topic: T, partition: 1, offset: '41' }]);
      expect(t.watermark(T, 0)).toBe('1');
    });
  });

  describe('commit lifecycle', () => {
    it('at most ONE commit is in flight per partition; the newest watermark follows it', async () => {
      const { t, c } = tracker('manual');
      const hs = ['1', '2', '3'].map((o) => t.register(T, 0, o));
      t.complete(hs[0]);
      t.complete(hs[1]);
      t.complete(hs[2]);
      t.flushCommits();
      expect(c.calls.map((x) => x.offset)).toEqual(['2']); // only the first; the rest wait
      c.pending[0].resolve();
      await settle(); await settle();
      expect(c.calls.map((x) => x.offset)).toEqual(['2', '4']); // superseded by the latest watermark
    });

    it('a failed commit keeps every DONE state and does not advance the confirmed position', async () => {
      const { t, c } = tracker('manual');
      t.complete(t.register(T, 0, '1'));
      c.pending[0].reject(new Error('REBALANCE_IN_PROGRESS'));
      await settle(); await settle();
      expect(t.committedTo(T, 0)).toBeNull();
      expect(t.watermark(T, 0)).toBe('2'); // still DONE logically
      t.flushCommits(); // the tick retries the latest watermark
      expect(c.calls.map((x) => x.offset)).toEqual(['2', '2']);
      c.pending[1].resolve();
      await settle();
      expect(t.committedTo(T, 0)).toBe('2');
    });

    it('a later, higher watermark supersedes a failed lower commit', async () => {
      const { t, c } = tracker('manual');
      const a = t.register(T, 0, '1');
      const b = t.register(T, 0, '2');
      t.complete(a);
      t.complete(b); // in flight for '2' - this one waits
      c.pending[0].reject(new Error('transient'));
      await settle(); await settle();
      expect(c.calls.map((x) => x.offset)).toEqual(['2', '3']); // jumps straight to the latest
      c.pending[1].resolve();
      await settle();
      expect(t.committedTo(T, 0)).toBe('3');
    });
  });

  describe('epoch fence', () => {
    it('a completion from an OLD epoch marks nothing and commits nothing after a new GROUP_JOIN', async () => {
      const { t, c } = tracker();
      const old = t.register(T, 0, '10');
      t.onAssigned({ [T]: [0] }); // rebalance: same partition, new epoch
      const fresh = t.register(T, 0, '10'); // the new owner's copy of the same record
      t.complete(old);
      await settle();
      expect(c.fn).not.toHaveBeenCalled();
      expect(t.watermark(T, 0)).toBe('10'); // the new epoch's record is still pending
      t.complete(fresh);
      await settle();
      expect(c.calls.map((x) => x.offset)).toEqual(['11']);
    });

    it('REBALANCING / STOP / CRASH / DISCONNECT (invalidate) make every earlier handle inert', async () => {
      const { t, c } = tracker();
      const h = t.register(T, 0, '1');
      t.invalidate();
      t.complete(h);
      t.flushCommits();
      await settle();
      expect(c.fn).not.toHaveBeenCalled();
      expect(t.watermark(T, 0)).toBeNull();
    });

    it('a stale epoch cannot issue a commit even when its in-flight commit settles afterwards', async () => {
      const { t, c } = tracker('manual');
      const a = t.register(T, 0, '1');
      const b = t.register(T, 0, '2');
      t.complete(a);           // commit '2' in flight
      t.complete(b);           // would want '3' next
      t.invalidate();          // ownership lost
      c.pending[0].resolve();  // the old commit settles
      await settle(); await settle();
      expect(c.calls.map((x) => x.offset)).toEqual(['2']); // no follow-up commit from the stale epoch
    });

    it('the fence check and the commit call happen in the same synchronous turn (no yield between)', () => {
      const { t, c } = tracker('manual');
      const h = t.register(T, 0, '1');
      t.complete(h);
      // Synchronously, before any await: the commit has ALREADY been initiated by complete().
      expect(c.calls).toEqual([{ topic: T, partition: 0, offset: '2' }]);

      const { t: t2, c: c2 } = tracker('manual');
      const h2 = t2.register(T, 0, '1');
      t2.invalidate(); // an epoch change BEFORE completion...
      t2.complete(h2);
      expect(c2.calls).toEqual([]); // ...means no commit is ever initiated
    });

    it('a commit that throws synchronously is contained and retried later', async () => {
      let n = 0;
      const t = new PartitionCommitTracker('test', () => {
        n++;
        if (n === 1) throw new Error('sync throw');
        return Promise.resolve();
      });
      t.onAssigned({ [T]: [0] });
      t.complete(t.register(T, 0, '1'));
      await settle(); await settle();
      t.flushCommits();
      await settle();
      expect(n).toBe(2);
      expect(t.committedTo(T, 0)).toBe('2');
    });
  });
});

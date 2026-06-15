import { BatchBuffer } from './batch.buffer';

describe('BatchBuffer', () => {
  beforeEach(() => jest.useFakeTimers());
  afterEach(() => jest.useRealTimers());

  describe('size-based flush', () => {
    it('does not flush when below maxSize', async () => {
      const onFlush = jest.fn().mockResolvedValue(undefined);
      const buf = new BatchBuffer<number>(3, 0, onFlush);
      buf.add(1);
      buf.add(2);
      await Promise.resolve();
      expect(onFlush).not.toHaveBeenCalled();
    });

    it('flushes immediately when maxSize is reached', async () => {
      const onFlush = jest.fn().mockResolvedValue(undefined);
      const buf = new BatchBuffer<number>(3, 0, onFlush);
      buf.add(1);
      buf.add(2);
      buf.add(3); // triggers flush
      await Promise.resolve();
      expect(onFlush).toHaveBeenCalledTimes(1);
      expect(onFlush).toHaveBeenCalledWith([1, 2, 3]);
    });

    it('clears items after size flush', async () => {
      const onFlush = jest.fn().mockResolvedValue(undefined);
      const buf = new BatchBuffer<number>(2, 0, onFlush);
      buf.add(1);
      buf.add(2);
      await Promise.resolve();
      expect(buf.size()).toBe(0);
    });

    it('accumulates a new batch after a size flush', async () => {
      const onFlush = jest.fn().mockResolvedValue(undefined);
      const buf = new BatchBuffer<number>(2, 0, onFlush);
      buf.add(1);
      buf.add(2); // flush
      await Promise.resolve();
      buf.add(3);
      expect(buf.size()).toBe(1);
    });
  });

  describe('manual flush', () => {
    it('flushes items when flush() is called explicitly', async () => {
      const onFlush = jest.fn().mockResolvedValue(undefined);
      const buf = new BatchBuffer<string>(100, 0, onFlush);
      buf.add('a');
      buf.add('b');
      await buf.flush();
      expect(onFlush).toHaveBeenCalledWith(['a', 'b']);
    });

    it('does not call onFlush when buffer is empty', async () => {
      const onFlush = jest.fn().mockResolvedValue(undefined);
      const buf = new BatchBuffer<string>(100, 0, onFlush);
      await buf.flush();
      expect(onFlush).not.toHaveBeenCalled();
    });

    it('clears items after manual flush', async () => {
      const onFlush = jest.fn().mockResolvedValue(undefined);
      const buf = new BatchBuffer<string>(100, 0, onFlush);
      buf.add('a');
      await buf.flush();
      expect(buf.size()).toBe(0);
    });

    it('calling flush() twice only sends items once', async () => {
      const onFlush = jest.fn().mockResolvedValue(undefined);
      const buf = new BatchBuffer<string>(100, 0, onFlush);
      buf.add('a');
      await buf.flush();
      await buf.flush(); // second flush — buffer is empty
      expect(onFlush).toHaveBeenCalledTimes(1);
    });
  });

  describe('internal timer flush (maxAgeMs > 0)', () => {
    it('flushes after maxAgeMs when under maxSize', async () => {
      const onFlush = jest.fn().mockResolvedValue(undefined);
      const buf = new BatchBuffer<number>(100, 200, onFlush);
      buf.add(1);
      expect(onFlush).not.toHaveBeenCalled();
      jest.advanceTimersByTime(200);
      await Promise.resolve();
      expect(onFlush).toHaveBeenCalledWith([1]);
    });

    it('timer is cancelled when size flush fires first', async () => {
      const onFlush = jest.fn().mockResolvedValue(undefined);
      const buf = new BatchBuffer<number>(2, 500, onFlush);
      buf.add(1);
      buf.add(2); // size flush fires
      await Promise.resolve();
      jest.advanceTimersByTime(500); // timer should not fire again
      await Promise.resolve();
      expect(onFlush).toHaveBeenCalledTimes(1);
    });
  });
});

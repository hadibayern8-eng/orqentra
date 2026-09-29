import 'reflect-metadata';

// The exact Redis commands are the contract: EXISTS for the pre-check, and a plain expiring
// SET - never NX - for the completed-handoff mark. ioredis is replaced so the arguments that
// would reach the server are asserted verbatim.
const existsCmd = jest.fn();
const setCmd = jest.fn();
jest.mock('ioredis', () => ({
  __esModule: true,
  default: jest.fn().mockImplementation(() => ({
    exists: existsCmd,
    set: setCmd,
    on: jest.fn(),
    quit: jest.fn(),
    status: 'ready',
  })),
}));

import { RedisService } from './redis.service';

describe('RedisService dedup commands', () => {
  let service: RedisService;

  beforeEach(() => {
    existsCmd.mockReset();
    setCmd.mockReset();
    service = new RedisService();
    service.onModuleInit();
  });

  it('exists() issues EXISTS <key> and is true only for a present key', async () => {
    existsCmd.mockResolvedValueOnce(1).mockResolvedValueOnce(0);

    await expect(service.exists('dedup:k')).resolves.toBe(true);
    await expect(service.exists('dedup:k')).resolves.toBe(false);
    expect(existsCmd).toHaveBeenNthCalledWith(1, 'dedup:k');
  });

  it('exists() propagates a Redis failure instead of reporting the key as absent', async () => {
    existsCmd.mockRejectedValueOnce(new Error('connection lost'));

    await expect(service.exists('dedup:k')).rejects.toThrow('connection lost');
  });

  it('markProcessed() issues exactly SET <key> 1 EX <ttl>, with no NX', async () => {
    setCmd.mockResolvedValueOnce('OK');

    await service.markProcessed('dedup:k', 3600);

    expect(setCmd).toHaveBeenCalledTimes(1);
    expect(setCmd).toHaveBeenCalledWith('dedup:k', '1', 'EX', 3600);
    expect(setCmd.mock.calls[0]).not.toContain('NX');
  });

  it('markProcessed() propagates a Redis failure', async () => {
    setCmd.mockRejectedValueOnce(new Error('READONLY'));

    await expect(service.markProcessed('dedup:k', 3600)).rejects.toThrow('READONLY');
  });

  it('the claim-before-publish primitive is gone', () => {
    expect((service as unknown as Record<string, unknown>).setNxEx).toBeUndefined();
  });
});

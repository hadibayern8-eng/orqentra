import { ValidateStartupError } from './config/validate-env';

/**
 * E3 — the startup sequence, with the pool module replaced so no server is needed: configuration is checked BEFORE a
 * pool exists, and a posture refusal closes the pool and propagates. There is no path that returns a runtime without
 * a passed posture check. The real-PostgreSQL proof is event-type-enforcement.integration.spec.ts.
 */

const end = jest.fn().mockResolvedValue(undefined);
const createContractPool = jest.fn(() => ({ end }));
const assertContractDatabasePosture = jest.fn();
jest.mock('./database/contract-database', () => ({
  createContractPool: (...args: unknown[]) => (createContractPool as (...a: unknown[]) => unknown)(...args),
  assertContractDatabasePosture: (...args: unknown[]) => assertContractDatabasePosture(...args),
}));

// eslint-disable-next-line @typescript-eslint/no-var-requires
const { prepareValidateRuntime } = require('./bootstrap') as typeof import('./bootstrap');

const VALID = {
  POSTGRES_HOST: 'h',
  POSTGRES_PORT: '5432',
  POSTGRES_DB: 'd',
  POSTGRES_USER: 'orqentra_validate',
  POSTGRES_PASSWORD: 'p',
};

describe('prepareValidateRuntime', () => {
  beforeEach(() => jest.clearAllMocks());

  it('missing configuration → refused BEFORE any pool is created', async () => {
    await expect(prepareValidateRuntime({})).rejects.toBeInstanceOf(ValidateStartupError);
    expect(createContractPool).not.toHaveBeenCalled();
  });

  it('a wrong POSTGRES_USER → refused BEFORE any pool is created', async () => {
    await expect(prepareValidateRuntime({ ...VALID, POSTGRES_USER: 'orqentra_dev' })).rejects.toThrow('POSTGRES_USER');
    expect(createContractPool).not.toHaveBeenCalled();
  });

  it('a posture refusal → the pool is ENDED and the refusal propagates (no runtime)', async () => {
    assertContractDatabasePosture.mockRejectedValueOnce(new ValidateStartupError('posture'));
    await expect(prepareValidateRuntime(VALID)).rejects.toThrow('posture');
    expect(end).toHaveBeenCalledTimes(1);
  });

  it('a verified posture → the runtime, marked verified, over the created pool', async () => {
    assertContractDatabasePosture.mockResolvedValueOnce(undefined);
    const runtime = await prepareValidateRuntime(VALID);
    expect(runtime.status).toEqual({ verified: true });
    expect(runtime.pool).toBe(createContractPool.mock.results[0].value);
    expect(assertContractDatabasePosture).toHaveBeenCalledWith(runtime.pool);
    expect(end).not.toHaveBeenCalled();
  });
});

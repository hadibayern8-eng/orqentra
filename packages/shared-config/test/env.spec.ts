import { z } from 'zod';
import { loadEnv, loadBaseEnv, baseEnvSchema } from '../src/env.js';

const VALID_BASE_ENV: NodeJS.ProcessEnv = {
  NODE_ENV: 'test',
  LOG_LEVEL: 'debug',
  KAFKA_BROKER_HOST: 'localhost',
  KAFKA_BROKER_PORT: '9092',
  POSTGRES_HOST: 'localhost',
  POSTGRES_PORT: '5432',
  POSTGRES_DB: 'orqentra',
  POSTGRES_USER: 'orqentra_dev',
  POSTGRES_PASSWORD: 'test_password',
  REDIS_HOST: 'localhost',
  REDIS_PORT: '6379',
  REDIS_PASSWORD: 'test_redis_password',
};

describe('loadEnv', () => {
  it('parses a valid base env without errors', () => {
    const config = loadBaseEnv(VALID_BASE_ENV);
    expect(config.NODE_ENV).toBe('test');
    expect(config.KAFKA_BROKER_HOST).toBe('localhost');
    expect(config.KAFKA_BROKER_PORT).toBe(9092);
    expect(config.POSTGRES_PORT).toBe(5432);
    expect(config.REDIS_PORT).toBe(6379);
  });

  it('coerces port strings to numbers', () => {
    const config = loadBaseEnv({ ...VALID_BASE_ENV, KAFKA_BROKER_PORT: '9093' });
    expect(config.KAFKA_BROKER_PORT).toBe(9093);
  });

  it('applies defaults when optional vars are absent', () => {
    const env = { ...VALID_BASE_ENV };
    delete env['KAFKA_BROKER_PORT'];
    delete env['LOG_LEVEL'];
    const config = loadBaseEnv(env);
    expect(config.KAFKA_BROKER_PORT).toBe(9092);
    expect(config.LOG_LEVEL).toBe('info');
  });

  it('throws a descriptive error when a required field is missing', () => {
    const env = { ...VALID_BASE_ENV };
    delete env['POSTGRES_PASSWORD'];
    expect(() => loadBaseEnv(env)).toThrow('Configuration error');
    expect(() => loadBaseEnv(env)).toThrow('POSTGRES_PASSWORD');
  });

  it('throws when NODE_ENV is an invalid value', () => {
    expect(() => loadBaseEnv({ ...VALID_BASE_ENV, NODE_ENV: 'staging' })).toThrow(
      'Configuration error',
    );
  });

  it('throws when KAFKA_BROKER_HOST is empty string', () => {
    expect(() => loadBaseEnv({ ...VALID_BASE_ENV, KAFKA_BROKER_HOST: '' })).toThrow(
      'Configuration error',
    );
  });

  it('supports service-specific schema extensions', () => {
    const serviceSchema = baseEnvSchema.extend({
      CLICKHOUSE_HOST: z.string().min(1),
      CLICKHOUSE_PORT: z.coerce.number().default(8123),
    });

    const config = loadEnv(serviceSchema, {
      ...VALID_BASE_ENV,
      CLICKHOUSE_HOST: 'localhost',
    });

    expect(config.CLICKHOUSE_HOST).toBe('localhost');
    expect(config.CLICKHOUSE_PORT).toBe(8123);
  });

  it('throws when an extended required field is missing', () => {
    const serviceSchema = baseEnvSchema.extend({
      CLICKHOUSE_HOST: z.string().min(1),
    });

    expect(() => loadEnv(serviceSchema, VALID_BASE_ENV)).toThrow('CLICKHOUSE_HOST');
  });
});

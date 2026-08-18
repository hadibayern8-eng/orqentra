import { iamEnvSchema, loadIamEnv } from '../src/config/iam.config.js';

const VALID_ENV = {
  NODE_ENV: 'test',
  LOG_LEVEL: 'info',
  KAFKA_BROKER_HOST: 'localhost',
  KAFKA_BROKER_PORT: '9092',
  POSTGRES_HOST: 'localhost',
  POSTGRES_PORT: '5432',
  POSTGRES_DB: 'orqentra',
  POSTGRES_USER: 'orqentra_dev',
  POSTGRES_PASSWORD: 'test_password',
  REDIS_HOST: 'localhost',
  REDIS_PORT: '6379',
  REDIS_PASSWORD: 'test_redis',
  JWT_PRIVATE_KEY: '-----BEGIN RSA PRIVATE KEY-----\nMIItest\n-----END RSA PRIVATE KEY-----',
  JWT_PUBLIC_KEY: '-----BEGIN PUBLIC KEY-----\nMIItest\n-----END PUBLIC KEY-----',
  JWT_ISSUER: 'orqentra-iam-test',
  // MFA seeds are encrypted with Vault Transit, so both are REQUIRED: a service that started
  // without them would accept enrollment and then be unable to verify anything.
  VAULT_ADDR: 'http://127.0.0.1:8210',
  ORQENTRA_VAULT_IAM_TOKEN: 'test-iam-transit-token-not-real',
};

describe('IAM config schema', () => {
  it('parses a complete valid environment', () => {
    const result = iamEnvSchema.safeParse(VALID_ENV);
    expect(result.success).toBe(true);
  });

  it('applies default PORT 3001', () => {
    const result = iamEnvSchema.safeParse(VALID_ENV);
    expect(result.success).toBe(true);
    if (result.success) {
      expect(result.data.PORT).toBe(3001);
    }
  });

  it('applies default JWT_EXPIRES_IN 900', () => {
    const result = iamEnvSchema.safeParse(VALID_ENV);
    expect(result.success).toBe(true);
    if (result.success) {
      expect(result.data.JWT_EXPIRES_IN).toBe(900);
    }
  });

  it('applies default REFRESH_TOKEN_EXPIRES_DAYS 7', () => {
    const result = iamEnvSchema.safeParse(VALID_ENV);
    expect(result.success).toBe(true);
    if (result.success) {
      expect(result.data.REFRESH_TOKEN_EXPIRES_DAYS).toBe(7);
    }
  });

  it('transforms literal \\n in JWT keys to actual newlines', () => {
    const env = { ...VALID_ENV, JWT_PRIVATE_KEY: 'line1\\nline2' };
    const result = iamEnvSchema.safeParse(env);
    expect(result.success).toBe(true);
    if (result.success) {
      expect(result.data.JWT_PRIVATE_KEY).toBe('line1\nline2');
    }
  });

  it('accepts a custom PORT', () => {
    const env = { ...VALID_ENV, PORT: '4000' };
    const result = iamEnvSchema.safeParse(env);
    expect(result.success).toBe(true);
    if (result.success) {
      expect(result.data.PORT).toBe(4000);
    }
  });

  it('rejects missing JWT_PRIVATE_KEY', () => {
    const { JWT_PRIVATE_KEY: _, ...rest } = VALID_ENV;
    const result = iamEnvSchema.safeParse(rest);
    expect(result.success).toBe(false);
  });

  // The API validates this exact string. An unset issuer must stop the service rather than
  // let it mint tokens that every downstream service will reject.
  it('rejects missing JWT_ISSUER', () => {
    const { JWT_ISSUER: _, ...rest } = VALID_ENV;
    expect(iamEnvSchema.safeParse(rest).success).toBe(false);
  });

  it('rejects missing JWT_PUBLIC_KEY', () => {
    const { JWT_PUBLIC_KEY: _, ...rest } = VALID_ENV;
    const result = iamEnvSchema.safeParse(rest);
    expect(result.success).toBe(false);
  });

  it('rejects missing POSTGRES_PASSWORD', () => {
    const { POSTGRES_PASSWORD: _, ...rest } = VALID_ENV;
    const result = iamEnvSchema.safeParse(rest);
    expect(result.success).toBe(false);
  });

  it('rejects invalid NODE_ENV', () => {
    const result = iamEnvSchema.safeParse({ ...VALID_ENV, NODE_ENV: 'staging' });
    expect(result.success).toBe(false);
  });

  it('loadIamEnv throws a descriptive error when vars are missing', () => {
    expect(() => loadIamEnv({})).toThrow('Configuration error');
  });
});

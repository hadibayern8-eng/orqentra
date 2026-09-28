import { generateKeyPairSync } from 'node:crypto';
import { IngestStartupError, loadIngestEnv } from './ingest-env';

/** ITEM 12, S5a — the mandatory configuration fails closed and never echoes a value. */

const rsa = generateKeyPairSync('rsa', { modulusLength: 2048 });
const PUBLIC_PEM = rsa.publicKey.export({ type: 'spki', format: 'pem' }).toString();
const PRIVATE_PEM = rsa.privateKey.export({ type: 'pkcs8', format: 'pem' }).toString();
const SECRET_CANARY = 'CANARYpgpassword4e21';

function valid(overrides: Record<string, string | undefined> = {}): NodeJS.ProcessEnv {
  return {
    JWT_PUBLIC_KEY: PUBLIC_PEM,
    JWT_ISSUER: 'orqentra-iam',
    POSTGRES_HOST: 'postgres',
    POSTGRES_PORT: '5432',
    POSTGRES_DB: 'orqentra',
    POSTGRES_USER: 'orqentra_ingest',
    POSTGRES_PASSWORD: SECRET_CANARY,
    ...overrides,
  };
}

function refusal(env: NodeJS.ProcessEnv): IngestStartupError {
  try {
    loadIngestEnv(env);
  } catch (error) {
    expect(error).toBeInstanceOf(IngestStartupError);
    return error as IngestStartupError;
  }
  throw new Error('expected a refusal');
}

describe('loadIngestEnv', () => {
  it('accepts a complete configuration', () => {
    const config = loadIngestEnv(valid());
    expect(config.jwtIssuer).toBe('orqentra-iam');
    expect(config.database).toEqual({
      host: 'postgres', port: 5432, database: 'orqentra', user: 'orqentra_ingest', password: SECRET_CANARY,
    });
    expect(Object.isFrozen(config)).toBe(true);
  });

  it('accepts the escaped-newline PEM form, as IAM does', () => {
    const escaped = PUBLIC_PEM.replace(/\n/g, '\\n');
    expect(escaped).not.toContain('\n');
    expect(loadIngestEnv(valid({ JWT_PUBLIC_KEY: escaped })).jwtPublicKeyPem).toBe(PUBLIC_PEM);
  });

  it.each(['JWT_PUBLIC_KEY', 'JWT_ISSUER', 'POSTGRES_HOST', 'POSTGRES_PORT', 'POSTGRES_DB', 'POSTGRES_USER', 'POSTGRES_PASSWORD'])(
    'refuses when %s is missing, naming it',
    (name) => {
      const error = refusal(valid({ [name]: undefined }));
      expect(error.message).toContain(name);
    },
  );

  it.each(['', undefined])('refuses an empty issuer (%p)', (issuer) => {
    expect(refusal(valid({ JWT_ISSUER: issuer })).message).toContain('JWT_ISSUER');
  });

  it.each([
    ['the schema owner', 'orqentra_dev'],
    ['the API runtime role', 'orqentra_api'],
    ['IAM', 'orqentra_iam'],
    ['a case variant', 'ORQENTRA_INGEST'],
    ['whitespace', 'orqentra_ingest '],
  ])('refuses POSTGRES_USER as %s', (_label, user) => {
    expect(refusal(valid({ POSTGRES_USER: user })).message).toContain('POSTGRES_USER');
  });

  it.each(['0', '65536', 'abc', '5432.5'])('refuses POSTGRES_PORT %p', (port) => {
    expect(refusal(valid({ POSTGRES_PORT: port })).message).toContain('POSTGRES_PORT');
  });

  it.each([
    ['private key material', PRIVATE_PEM],
    ['a non-RSA key', generateKeyPairSync('ec', { namedCurve: 'P-256' }).publicKey.export({ type: 'spki', format: 'pem' }).toString()],
    ['a 1024-bit RSA key', generateKeyPairSync('rsa', { modulusLength: 1024 }).publicKey.export({ type: 'spki', format: 'pem' }).toString()],
    ['garbage', '-----BEGIN PUBLIC KEY-----\nnot-a-key\n-----END PUBLIC KEY-----'],
  ])('refuses JWT_PUBLIC_KEY that is %s', (_label, key) => {
    expect(refusal(valid({ JWT_PUBLIC_KEY: key })).message).toContain('JWT_PUBLIC_KEY');
  });

  it('never echoes a configured value in a refusal', () => {
    const messages = [
      refusal(valid({ POSTGRES_USER: 'orqentra_dev' })),
      refusal(valid({ POSTGRES_PORT: 'CANARYport' })),
      refusal(valid({ JWT_PUBLIC_KEY: PRIVATE_PEM })),
    ].map((e) => `${e.message}\n${e.stack}`).join('\n');

    expect(messages).not.toContain(SECRET_CANARY);
    expect(messages).not.toContain('CANARYport');
    expect(messages).not.toContain('orqentra_dev');
    expect(messages).not.toContain('PRIVATE KEY-----\n');
  });
});

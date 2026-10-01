import { loadValidateEnv, VALIDATE_DATABASE_ROLE, ValidateStartupError } from './validate-env';

/** E3 — the mandatory database configuration: fail closed, name variables only, never echo a value. */

const SECRET = 'CANARY-validate-password-7f31';
const VALID = {
  POSTGRES_HOST: 'db.internal.example',
  POSTGRES_PORT: '5432',
  POSTGRES_DB: 'orqentra',
  POSTGRES_USER: 'orqentra_validate',
  POSTGRES_PASSWORD: SECRET,
};

const refusal = (env: NodeJS.ProcessEnv) => {
  try {
    loadValidateEnv(env);
  } catch (e) {
    return e as ValidateStartupError;
  }
  throw new Error('expected a refusal');
};

describe('loadValidateEnv', () => {
  it('accepts the complete configuration and returns it frozen, with the literal role', () => {
    const config = loadValidateEnv(VALID);
    expect(config).toEqual({ host: 'db.internal.example', port: 5432, database: 'orqentra', user: 'orqentra_validate', password: SECRET });
    expect(Object.isFrozen(config)).toBe(true);
    expect(VALIDATE_DATABASE_ROLE).toBe('orqentra_validate');
  });

  it('refuses an EMPTY environment, naming every variable — there is no default and no fallback', () => {
    const error = refusal({});
    expect(error).toBeInstanceOf(ValidateStartupError);
    expect(error.message).toBe(
      'orqentra-validate configuration is missing or invalid: POSTGRES_HOST, POSTGRES_PORT, POSTGRES_DB, ' +
        'POSTGRES_USER, POSTGRES_PASSWORD. POSTGRES_USER must be orqentra_validate.',
    );
  });

  it.each(['POSTGRES_HOST', 'POSTGRES_PORT', 'POSTGRES_DB', 'POSTGRES_USER', 'POSTGRES_PASSWORD'])(
    'refuses a missing %s, naming it',
    (name) => {
      const env: NodeJS.ProcessEnv = { ...VALID };
      delete env[name];
      expect(refusal(env).message).toContain(`invalid: ${name}.`);
    },
  );

  it.each([
    ['the schema owner', 'orqentra_dev'],
    ['the ingest runtime role', 'orqentra_ingest'],
    ['the API runtime role', 'orqentra_api'],
    ['a case variant', 'Orqentra_Validate'],
    ['a padded name', 'orqentra_validate '],
    ['postgres', 'postgres'],
  ])('refuses POSTGRES_USER = %s — the user must be EXACTLY orqentra_validate', (_l, user) => {
    expect(refusal({ ...VALID, POSTGRES_USER: user }).message).toContain('invalid: POSTGRES_USER.');
  });

  it.each(['', '0', '65536', ' 5432', '5432abc', '0x1538', '54.32', '-1'])('refuses POSTGRES_PORT %j', (port) => {
    expect(refusal({ ...VALID, POSTGRES_PORT: port }).message).toContain('POSTGRES_PORT');
  });

  it.each(['POSTGRES_HOST', 'POSTGRES_DB', 'POSTGRES_PASSWORD'])('refuses an EMPTY %s', (name) => {
    expect(refusal({ ...VALID, [name]: '' }).message).toContain(name);
  });

  it('never echoes a configured value — not the password, host, database or a wrong user', () => {
    for (const env of [
      { ...VALID, POSTGRES_USER: 'CANARY-user' },
      { ...VALID, POSTGRES_PORT: 'CANARY-port' },
      { ...VALID, POSTGRES_DB: '' },
    ]) {
      const error = refusal(env);
      for (const value of [SECRET, 'db.internal.example', 'CANARY-user', 'CANARY-port']) {
        expect(error.message).not.toContain(value);
        expect(String(error.stack)).not.toContain(value);
      }
    }
  });
});

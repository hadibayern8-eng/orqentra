import {
  iamEnvSchema,
  isServicePrincipalConfigured,
  loadIamEnv,
} from '../src/config/iam.config.js';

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

  // ── Service principal: optional as a WHOLE, fail-closed in between ────────
  //
  // The dangerous state is the HALF-configured one. A client id with no verifier is an identity
  // nothing can authenticate; a verifier with no client id is an unreachable credential sitting in
  // configuration. Either is a deployment mistake, and a mistake in the configuration of a
  // platform-wide token minter must stop the service rather than degrade it.
  describe('service principal', () => {
    const CLIENT_ID = 'orqentra-api-connector-dispatch';
    const HASH = '$argon2id$v=19$m=65536,t=3,p=1$c2FsdHNhbHQ$aGFzaGhhc2g';

    const configured = {
      ...VALID_ENV,
      SERVICE_PRINCIPAL_CLIENT_ID: CLIENT_ID,
      SERVICE_PRINCIPAL_SECRET_HASH: HASH,
    };

    it('parses an environment with no service principal at all', () => {
      // Absence is a legitimate deployment: the token route simply never registers.
      expect(iamEnvSchema.safeParse(VALID_ENV).success).toBe(true);
    });

    it('parses a fully configured service principal', () => {
      expect(iamEnvSchema.safeParse(configured).success).toBe(true);
    });

    it.each([
      ['SERVICE_PRINCIPAL_CLIENT_ID'],
      ['SERVICE_PRINCIPAL_SECRET_HASH'],
    ])('REFUSES a partial configuration missing %s', (missing) => {
      const env: Record<string, unknown> = { ...configured };
      delete env[missing];

      const result = iamEnvSchema.safeParse(env);
      expect(result.success).toBe(false);
    });

    it.each([[''], ['   ']])(
      'treats a blank value %p as missing rather than as a credential',
      (blank) => {
        const result = iamEnvSchema.safeParse({
          ...configured,
          SERVICE_PRINCIPAL_SECRET_HASH: blank,
        });
        expect(result.success).toBe(false);
      },
    );

    it('names the missing field and never echoes a value', () => {
      const env: Record<string, unknown> = { ...configured };
      delete env.SERVICE_PRINCIPAL_SECRET_HASH;

      let message = '';
      try {
        loadIamEnv(env as NodeJS.ProcessEnv);
      } catch (err) {
        message = (err as Error).message;
      }

      expect(message).toContain('SERVICE_PRINCIPAL_SECRET_HASH');
      // Configuration errors are read from consoles and log files that are not necessarily as
      // protected as configuration is.
      expect(message).not.toContain(CLIENT_ID);
      expect(message).not.toContain(HASH);
    });

    // ── The hash field must hold a VERIFIER, never a secret ─────────────────

    it.each([
      ['a plaintext secret', 'super-secret-value-that-is-long-enough-to-pass'],
      ['a bare hex digest', 'a'.repeat(64)],
      ['an argon2i hash', '$argon2i$v=19$m=65536,t=3,p=1$c2FsdHNhbHQ$aGFzaGhhc2g'],
      ['a bcrypt hash', '$2b$12$abcdefghijklmnopqrstuv'],
      ['a truncated argon2id prefix', '$argon2id$v=19$m=65536'],
    ])('REFUSES %s in the hash field', (_label, value) => {
      // A plaintext secret here would be stored in configuration AND could never verify anything,
      // so the service would look configured and authenticate nobody.
      const result = iamEnvSchema.safeParse({
        ...configured,
        SERVICE_PRINCIPAL_SECRET_HASH: value,
      });
      expect(result.success).toBe(false);
    });

    // ── Token lifetime ──────────────────────────────────────────────────────

    it('defaults SERVICE_TOKEN_EXPIRES_IN to 300 seconds', () => {
      const result = iamEnvSchema.safeParse(configured);
      expect(result.success).toBe(true);
      if (result.success) expect(result.data.SERVICE_TOKEN_EXPIRES_IN).toBe(300);
    });

    it.each([['120'], ['300'], ['900']])('accepts the in-range lifetime %p', (value) => {
      const result = iamEnvSchema.safeParse({
        ...configured,
        SERVICE_TOKEN_EXPIRES_IN: value,
      });
      expect(result.success).toBe(true);
    });

    it.each([
      ['below the 60-second cache-margin floor', '119'],
      ['zero', '0'],
      ['negative', '-300'],
      ['above the 15-minute platform ceiling', '901'],
      ['a day', '86400'],
      ['fractional', '300.5'],
      ['not a number', 'soon'],
    ])('REFUSES the lifetime %s', (_label, value) => {
      const result = iamEnvSchema.safeParse({
        ...configured,
        SERVICE_TOKEN_EXPIRES_IN: value,
      });
      expect(result.success).toBe(false);
    });

    // ── Audience and scope are NOT configurable, deliberately ───────────────

    it('has no audience or scope variable to widen', () => {
      // The service token's audience (orqentra-ingest) and scope (events:publish) are code
      // constants. A configuration field — even one validated against an exact literal — would
      // still LOOK repurposable, and the property being protected is that an operator cannot
      // re-aim this principal at another service at all. Unexpressible beats validated.
      //
      // forbidNonWhitelisted is not in play for env parsing, so this asserts the parsed output
      // carries no such key rather than that the input was rejected.
      const result = iamEnvSchema.safeParse({
        ...configured,
        SERVICE_PRINCIPAL_AUDIENCE: 'orqentra-api',
        SERVICE_PRINCIPAL_SCOPE: 'admin',
      });

      expect(result.success).toBe(true);
      if (result.success) {
        const data = result.data as Record<string, unknown>;
        expect(data).not.toHaveProperty('SERVICE_PRINCIPAL_AUDIENCE');
        expect(data).not.toHaveProperty('SERVICE_PRINCIPAL_SCOPE');
      }
    });

    // ── The predicate the module registration uses ───────────────────────────

    describe('isServicePrincipalConfigured', () => {
      // THE AGREEMENT PROPERTY. ServicePrincipalModule.register() decides whether to map the route
      // using this predicate, and it runs during module evaluation — before bootstrap() calls
      // loadIamEnv(). Sharing one definition is what makes "the boot validator and the route
      // decision cannot disagree" structural rather than argued.
      it.each([
        ['both present', { SERVICE_PRINCIPAL_CLIENT_ID: CLIENT_ID, SERVICE_PRINCIPAL_SECRET_HASH: HASH }, true],
        ['neither present', {}, false],
        ['client id only', { SERVICE_PRINCIPAL_CLIENT_ID: CLIENT_ID }, false],
        ['hash only', { SERVICE_PRINCIPAL_SECRET_HASH: HASH }, false],
        ['blank client id', { SERVICE_PRINCIPAL_CLIENT_ID: '  ', SERVICE_PRINCIPAL_SECRET_HASH: HASH }, false],
        ['blank hash', { SERVICE_PRINCIPAL_CLIENT_ID: CLIENT_ID, SERVICE_PRINCIPAL_SECRET_HASH: '' }, false],
      ])('reports %s correctly', (_label, env, expected) => {
        expect(isServicePrincipalConfigured(env as NodeJS.ProcessEnv)).toBe(expected);
      });

      it('agrees with the schema on every combination', () => {
        // Where the predicate says "configured", the schema must parse. Where it says "not
        // configured", the schema must EITHER parse (nothing set) or refuse (partially set) —
        // never parse a half-configured principal into a bootable service.
        const cases: Array<Record<string, string>> = [
          {},
          { SERVICE_PRINCIPAL_CLIENT_ID: CLIENT_ID },
          { SERVICE_PRINCIPAL_SECRET_HASH: HASH },
          { SERVICE_PRINCIPAL_CLIENT_ID: CLIENT_ID, SERVICE_PRINCIPAL_SECRET_HASH: HASH },
        ];

        for (const extra of cases) {
          const env = { ...VALID_ENV, ...extra };
          const parses = iamEnvSchema.safeParse(env).success;
          const enabled = isServicePrincipalConfigured(env as NodeJS.ProcessEnv);
          const partial = Object.keys(extra).length === 1;

          expect(parses).toBe(!partial);
          expect(enabled).toBe(Object.keys(extra).length === 2);
          if (enabled) expect(parses).toBe(true);
        }
      });
    });
  });
});

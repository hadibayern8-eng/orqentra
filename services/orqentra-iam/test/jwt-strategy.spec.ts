import 'reflect-metadata';
import { Controller, Get, INestApplication, UseGuards } from '@nestjs/common';
import { ConfigService } from '@nestjs/config';
import { JwtModule, JwtService } from '@nestjs/jwt';
import { PassportModule } from '@nestjs/passport';
import { Test } from '@nestjs/testing';
import { generateKeyPairSync } from 'crypto';
import { JwtStrategy } from '../src/auth/jwt/jwt.strategy.js';
import { JwtAuthGuard } from '../src/auth/guards/jwt-auth.guard.js';

/**
 * IAM's OWN token validator, driven through the real passport chain.
 *
 * <p>
 * WHY THIS EXISTS. IAM is not only the issuer — it is a resource server too: logout and the whole
 * MFA self-service surface are authenticated user operations on tenant state. Before this,
 * JwtStrategy validated signature, algorithm, issuer and lifetime but NOT who the token was for,
 * so a token minted for orqentra-ingest — correctly signed, correct issuer, unexpired, carrying a
 * real org — would have authenticated here.
 * </p>
 *
 * <p>
 * Every case below is asserted as a 401 from a GUARDED ROUTE over real HTTP, not as a direct call
 * to validate(). That is the point: audience, algorithm, issuer and lifetime are enforced by
 * passport-jwt BEFORE validate() is ever reached, so a unit call to validate() would prove nothing
 * about them and would quietly pass a token the real chain rejects — or worse, quietly fail one it
 * accepts.
 * </p>
 */

const ISSUER = 'orqentra-iam-strategy-proof';
const ORG = '00000000-0000-0000-0000-000000000001';
const USER = 'bbbbbbbb-0000-0000-0000-000000000001';

const rsa = generateKeyPairSync('rsa', { modulusLength: 2048 });
const PRIVATE_PEM = rsa.privateKey.export({ type: 'pkcs1', format: 'pem' }).toString();
const PUBLIC_PEM = rsa.publicKey.export({ type: 'spki', format: 'pem' }).toString();

const foreign = generateKeyPairSync('rsa', { modulusLength: 2048 });
const FOREIGN_PRIVATE_PEM = foreign.privateKey
  .export({ type: 'pkcs1', format: 'pem' })
  .toString();

/** A route that requires nothing but a valid token, so only authentication is under test. */
@Controller('probe')
class ProbeController {
  @UseGuards(JwtAuthGuard)
  @Get()
  ok(): { ok: true } {
    return { ok: true };
  }
}

/** The human claim set as AuthService.issueAccessToken builds it. */
const humanClaims = (overrides: Record<string, unknown> = {}): Record<string, unknown> => ({
  sub: USER,
  org: ORG,
  role: 'admin',
  token_use: 'user',
  jti: 'aaaaaaaa-0000-0000-0000-00000000000f',
  ...overrides,
});

describe('JwtStrategy (real passport chain)', () => {
  jest.setTimeout(60_000);

  let app: INestApplication;
  let baseUrl: string;
  let signer: JwtService;

  beforeAll(async () => {
    const moduleRef = await Test.createTestingModule({
      imports: [
        PassportModule.register({ defaultStrategy: 'jwt' }),
        JwtModule.register({
          privateKey: PRIVATE_PEM,
          publicKey: PUBLIC_PEM,
          signOptions: { algorithm: 'RS256', issuer: ISSUER, expiresIn: 900 },
        }),
      ],
      controllers: [ProbeController],
      providers: [
        JwtStrategy,
        JwtAuthGuard,
        {
          provide: ConfigService,
          useValue: {
            getOrThrow: (key: string) => {
              if (key === 'JWT_ISSUER') return ISSUER;
              if (key === 'JWT_PUBLIC_KEY') return PUBLIC_PEM;
              throw new Error(`unexpected config key ${key}`);
            },
          },
        },
      ],
    }).compile();

    app = moduleRef.createNestApplication({ logger: false });
    app.setGlobalPrefix('v1');
    await app.init();
    await app.listen(0, '127.0.0.1');
    baseUrl = await app.getUrl();
    signer = moduleRef.get(JwtService);
  });

  afterAll(async () => {
    await app?.close();
  });

  const probe = async (token: string): Promise<number> => {
    const res = await fetch(`${baseUrl}/v1/probe`, {
      headers: { Authorization: `Bearer ${token}` },
    });
    return res.status;
  };

  /** Signs with the trusted key unless a foreign key is supplied. */
  const sign = (
    claims: Record<string, unknown>,
    options: Record<string, unknown> = {},
  ): string => signer.sign(claims, options as never);

  // ── The positive case ─────────────────────────────────────────────────────

  it('accepts a human token addressed to BOTH resource servers', async () => {
    // The real shape: orqentra-iam is present alongside orqentra-api, and membership is what
    // satisfies the audience check — not an exact match on the whole array.
    const token = sign(humanClaims(), { audience: ['orqentra-api', 'orqentra-iam'] });
    await expect(probe(token)).resolves.toBe(200);
  });

  it('accepts a token addressed to orqentra-iam alone', async () => {
    // Not the shape IAM mints, but it must not depend on orqentra-api being listed: the rule is
    // "my identity is among the recipients", nothing more.
    const token = sign(humanClaims(), { audience: 'orqentra-iam' });
    await expect(probe(token)).resolves.toBe(200);
  });

  // ── Audience ──────────────────────────────────────────────────────────────

  it('rejects a token with NO audience claim at all', async () => {
    // The pre-S1a human token. Absent, not empty: only a genuinely missing claim proves there is
    // no default-audience fallback.
    const token = sign(humanClaims());
    await expect(probe(token)).resolves.toBe(401);
  });

  it('rejects a token addressed to another service', async () => {
    const token = sign(humanClaims(), { audience: 'orqentra-reports' });
    await expect(probe(token)).resolves.toBe(401);
  });

  it('rejects a token addressed ONLY to orqentra-api', async () => {
    // A human token that somehow lost this audience must not still work here.
    const token = sign(humanClaims(), { audience: 'orqentra-api' });
    await expect(probe(token)).resolves.toBe(401);
  });

  it('rejects an ingest service token', async () => {
    // THE CASE THIS FILE EXISTS FOR: valid signature, valid issuer, unexpired, real org — and no
    // business whatsoever at a human route.
    const token = sign(
      { sub: 'orqentra-api', org: ORG, token_use: 'service', scope: 'events:publish' },
      { audience: 'orqentra-ingest' },
    );
    await expect(probe(token)).resolves.toBe(401);
  });

  it('rejects a case-variant audience', async () => {
    const token = sign(humanClaims(), { audience: 'Orqentra-IAM' });
    await expect(probe(token)).resolves.toBe(401);
  });

  // ── token_use ─────────────────────────────────────────────────────────────

  it('rejects a token with NO token_use claim', async () => {
    const claims = humanClaims();
    delete claims.token_use;
    const token = sign(claims, { audience: 'orqentra-iam' });
    await expect(probe(token)).resolves.toBe(401);
  });

  it('rejects token_use=service even when the audience is correct', async () => {
    // Audience and token_use are INDEPENDENT controls. Neither is permitted to be the only thing
    // separating the two principal classes, so this proves the second one alone suffices.
    const token = sign(humanClaims({ token_use: 'service' }), { audience: 'orqentra-iam' });
    await expect(probe(token)).resolves.toBe(401);
  });

  it.each([['User'], ['USER'], ['user ']])(
    'rejects the case- or whitespace-variant token_use %p',
    async (value) => {
      const token = sign(humanClaims({ token_use: value }), { audience: 'orqentra-iam' });
      await expect(probe(token)).resolves.toBe(401);
    },
  );

  // ── The controls that already existed, re-proved alongside the new ones ───

  it('rejects an expired token', async () => {
    const token = sign(humanClaims(), { audience: 'orqentra-iam', expiresIn: -10 });
    await expect(probe(token)).resolves.toBe(401);
  });

  it('rejects a token from another issuer', async () => {
    const token = sign(humanClaims(), { audience: 'orqentra-iam', issuer: 'somebody-else' });
    await expect(probe(token)).resolves.toBe(401);
  });

  it('rejects a valid signature made with the WRONG key', async () => {
    const foreignSigner = new JwtService({
      privateKey: FOREIGN_PRIVATE_PEM,
      signOptions: { algorithm: 'RS256', issuer: ISSUER, expiresIn: 900 },
    });
    const token = foreignSigner.sign(humanClaims(), { audience: 'orqentra-iam' } as never);
    await expect(probe(token)).resolves.toBe(401);
  });

  it('rejects an unsigned alg:none token', async () => {
    // Hand-built rather than signed: no library will emit this, and accepting it would make
    // signatures optional.
    const b64 = (o: unknown): string =>
      Buffer.from(JSON.stringify(o)).toString('base64url');
    const none = `${b64({ alg: 'none', typ: 'JWT' })}.${b64({
      ...humanClaims(),
      iss: ISSUER,
      aud: 'orqentra-iam',
      exp: Math.floor(Date.now() / 1000) + 900,
    })}.`;
    await expect(probe(none)).resolves.toBe(401);
  });

  // ── The pre-existing required claims, unchanged ───────────────────────────

  it.each([['sub'], ['org'], ['role']])(
    'still rejects a token missing the required %s claim',
    async (claim) => {
      const claims = humanClaims();
      delete claims[claim];
      const token = sign(claims, { audience: 'orqentra-iam' });
      await expect(probe(token)).resolves.toBe(401);
    },
  );

  it('rejects a request with no Authorization header', async () => {
    const res = await fetch(`${baseUrl}/v1/probe`);
    expect(res.status).toBe(401);
  });
});

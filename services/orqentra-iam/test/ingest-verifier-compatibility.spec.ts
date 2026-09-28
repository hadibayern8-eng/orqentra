import 'reflect-metadata';
import { generateKeyPairSync } from 'crypto';
import type { DynamicModule, FactoryProvider } from '@nestjs/common';
import { ConfigService } from '@nestjs/config';
import { JwtModule, JwtModuleOptions, JwtService } from '@nestjs/jwt';
import { Test } from '@nestjs/testing';
import { AuthModule } from '../src/auth/auth.module.js';
import { AuthService } from '../src/auth/auth.service.js';
import { ServicePrincipalService } from '../src/auth/service-principal/service-principal.service.js';
import { hashSecret } from '../src/common/crypto/argon2-parameters.js';
import { RateLimitService } from '../src/redis/rate-limit.service.js';
import { UsersService } from '../src/users/users.service.js';
import { OrganizationsService } from '../src/organizations/organizations.service.js';
import { SessionFamilyRepository } from '../src/auth/repositories/session-family.repository.js';
import { MembershipsService } from '../src/memberships/memberships.service.js';
import { AuditService } from '../src/audit/audit.service.js';
import { TenantContext } from '../src/database/tenant-context.js';
import { MfaService } from '../src/mfa/mfa.service.js';
import { MfaChallengeService } from '../src/mfa/mfa-challenge.service.js';
import type { UserEntity } from '../src/users/entities/user.entity.js';
import type { OrganizationMembershipEntity } from '../src/memberships/entities/organization-membership.entity.js';
// TEST-ONLY cross-service import. orqentra-iam gains no runtime or package dependency on
// orqentra-ingest: this file is never compiled into IAM's build, and the verifier resolves its own
// jsonwebtoken from orqentra-ingest's node_modules.
import {
  ServiceTokenRejection,
  ServiceTokenVerifier,
} from '../../orqentra-ingest/src/auth/service-token-verifier';

/**
 * ISSUER → VERIFIER COMPATIBILITY (Item 12, S3a gate).
 *
 * <p>
 * The ingest verifier is stricter than "a valid JWT": it requires iat, a single-string aud, exact
 * token_use and scope, a canonical lowercase org, non-empty sub and jti, and the ABSENCE of role,
 * platform_role and amr. This suite proves the REAL production issuance code satisfies all of it,
 * and that the REAL human issuance code cannot.
 * </p>
 *
 * <h3>Nothing here is a restatement of production</h3>
 * <ul>
 *   <li><b>The signer</b> is built from the JwtModule options factory registered in the real
 *       AuthModule, read out of its module metadata and invoked with test configuration — so the
 *       algorithm, issuer and default lifetime are whatever production registers, not a copy.</li>
 *   <li><b>The service token</b> comes from ServicePrincipalService.issueToken — the method behind
 *       POST /v1/auth/service-token — including a REAL Argon2id verification of the client secret.
 *       Only Redis rate limiting is stubbed; it decides whether a token is issued, never its shape.</li>
 *   <li><b>The human token</b> comes from AuthService.issueAccessToken, the single human minting
 *       path shared by login, MFA verify and refresh.</li>
 *   <li><b>The verifier</b> is the real orqentra-ingest ServiceTokenVerifier on the real clock.</li>
 * </ul>
 *
 * <h3>How drift is caught</h3>
 * <p>
 * A change to the service claim set, the sign options, the shared JwtModule registration or the
 * verifier's contract fails here. The exact-key-set assertion also catches a NEW claim added on the
 * issuer side, which the verifier would silently ignore today but which deserves a deliberate
 * decision. orqentra-ingest's own service-token.contract.spec.ts separately pins the vocabulary.
 * </p>
 */

const ISSUER = 'orqentra-iam-compat-test';
const CLIENT_ID = 'orqentra-api-connector-dispatch';
const CLIENT_SECRET = 'compat-test-secret-'.padEnd(48, 'x');
const ORG = 'c0a80121-7f4e-4b2a-9d3c-5e6f7a8b9c0d';
const SEEDED_ORG = '00000000-0000-0000-0000-000000000001';

const rsa = generateKeyPairSync('rsa', { modulusLength: 2048 });
const PRIVATE_PEM = rsa.privateKey.export({ type: 'pkcs1', format: 'pem' }).toString();
const PUBLIC_PEM = rsa.publicKey.export({ type: 'spki', format: 'pem' }).toString();

function configService(values: Record<string, unknown>): ConfigService {
  return {
    getOrThrow: (key: string) => {
      if (values[key] === undefined) throw new Error(`missing ${key}`);
      return values[key];
    },
    get: (key: string, fallback?: unknown) => values[key] ?? fallback,
  } as unknown as ConfigService;
}

/** The JwtService production would construct, from AuthModule's own registered factory. */
function productionJwtService(): JwtService {
  const imports = Reflect.getMetadata('imports', AuthModule) as unknown[];
  const jwtImports = imports.filter((m) => (m as DynamicModule)?.module === JwtModule) as DynamicModule[];
  expect(jwtImports).toHaveLength(1);
  const optionsProvider = (jwtImports[0].providers ?? []).find(
    (p) => (p as FactoryProvider).provide === 'JWT_MODULE_OPTIONS',
  ) as FactoryProvider<JwtModuleOptions> | undefined;
  expect(optionsProvider?.useFactory).toBeInstanceOf(Function);

  const options = optionsProvider!.useFactory(
    configService({ JWT_PRIVATE_KEY: PRIVATE_PEM, JWT_PUBLIC_KEY: PUBLIC_PEM, JWT_ISSUER: ISSUER }),
  ) as JwtModuleOptions;
  // The factory is what production runs; assert the two properties the verifier depends on came
  // from it rather than from this test.
  expect(options.signOptions?.algorithm).toBe('RS256');
  expect(options.signOptions?.issuer).toBe(ISSUER);
  return new JwtService(options);
}

function decodeSegment(token: string, index: 0 | 1): Record<string, unknown> {
  return JSON.parse(Buffer.from(token.split('.')[index], 'base64url').toString('utf8'));
}

function ingestVerifier(): ServiceTokenVerifier {
  return new ServiceTokenVerifier({ publicKeyPem: PUBLIC_PEM, issuer: ISSUER });
}

describe('IAM service-token issuance → orqentra-ingest ServiceTokenVerifier', () => {
  let secretHash: string;

  beforeAll(async () => {
    secretHash = await hashSecret(CLIENT_SECRET);
  });

  async function servicePrincipal(extra: Record<string, unknown> = {}): Promise<ServicePrincipalService> {
    const moduleRef = await Test.createTestingModule({
      providers: [
        ServicePrincipalService,
        { provide: JwtService, useValue: productionJwtService() },
        {
          provide: RateLimitService,
          useValue: {
            check: jest.fn().mockResolvedValue(undefined),
            penalize: jest.fn().mockResolvedValue(undefined),
            reset: jest.fn().mockResolvedValue(undefined),
            enforce: jest.fn().mockResolvedValue(undefined),
          },
        },
        {
          provide: ConfigService,
          useValue: configService({
            SERVICE_PRINCIPAL_CLIENT_ID: CLIENT_ID,
            SERVICE_PRINCIPAL_SECRET_HASH: secretHash,
            ...extra,
          }),
        },
      ],
    }).compile();
    return moduleRef.get(ServicePrincipalService);
  }

  async function issue(organizationId: string, extra: Record<string, unknown> = {}) {
    const service = await servicePrincipal(extra);
    return service.issueToken(
      { clientId: CLIENT_ID, clientSecret: CLIENT_SECRET, organizationId },
      { clientIp: '127.0.0.1' },
    );
  }

  it('emits exactly the header and claim set the verifier contract expects', async () => {
    const { accessToken, expiresIn } = await issue(ORG);

    expect(decodeSegment(accessToken, 0)).toEqual({ alg: 'RS256', typ: 'JWT' });

    const claims = decodeSegment(accessToken, 1);
    // EXACT key set: a claim added OR removed on the issuer side fails here.
    expect(Object.keys(claims).sort()).toEqual(
      ['aud', 'exp', 'iat', 'iss', 'jti', 'org', 'scope', 'sub', 'token_use'],
    );
    expect(claims.aud).toBe('orqentra-ingest'); // a single STRING, not an array
    expect(claims.iss).toBe(ISSUER);
    expect(claims.token_use).toBe('service');
    expect(claims.scope).toBe('events:publish');
    expect(claims.org).toBe(ORG);
    expect(claims.sub).toBe(CLIENT_ID);
    expect(typeof claims.jti).toBe('string');
    expect((claims.jti as string).length).toBeGreaterThan(0);
    expect(Number.isInteger(claims.iat)).toBe(true);
    expect(Number.isInteger(claims.exp)).toBe(true);
    expect((claims.exp as number) - (claims.iat as number)).toBe(300);
    expect(expiresIn).toBe(300);
    for (const absent of ['nbf', 'role', 'platform_role', 'amr']) {
      expect(Object.prototype.hasOwnProperty.call(claims, absent)).toBe(false);
    }
  });

  it.each([
    ['a v4 organization id, default TTL', ORG, {}],
    ['the seeded all-zero organization id', SEEDED_ORG, {}],
    ['the minimum TTL', ORG, { SERVICE_TOKEN_EXPIRES_IN: 120 }],
    ['the maximum TTL', ORG, { SERVICE_TOKEN_EXPIRES_IN: 900 }],
  ])('the real issued token is ACCEPTED by the ingest verifier: %s', async (_label, org, extra) => {
    const { accessToken } = await issue(org, extra);
    const claims = decodeSegment(accessToken, 1);

    const result = ingestVerifier().verify(accessToken);

    expect(result).toEqual({
      ok: true,
      principal: {
        organizationId: org,
        subject: CLIENT_ID,
        tokenId: claims.jti,
        expiresAt: new Date((claims.exp as number) * 1000),
      },
    });
  });

  it('an upper-case organization id is minted by IAM and REFUSED by ingest (recorded, fail-closed)', async () => {
    // IAM validates organizationId case-insensitively and stamps it verbatim; ingest accepts only
    // the canonical lowercase form. S4's token client must request the lowercase form.
    const upper = ORG.toUpperCase();
    const { accessToken } = await issue(upper);
    expect(decodeSegment(accessToken, 1).org).toBe(upper);
    expect(ingestVerifier().verify(accessToken)).toEqual({
      ok: false,
      rejection: ServiceTokenRejection.Organization,
    });
  });
});

describe('IAM human access-token issuance → orqentra-ingest ServiceTokenVerifier', () => {
  async function authService(): Promise<AuthService> {
    const moduleRef = await Test.createTestingModule({
      providers: [
        AuthService,
        { provide: JwtService, useValue: productionJwtService() },
        { provide: ConfigService, useValue: configService({ JWT_ISSUER: ISSUER }) },
        { provide: UsersService, useValue: {} },
        { provide: OrganizationsService, useValue: {} },
        { provide: SessionFamilyRepository, useValue: {} },
        { provide: MembershipsService, useValue: {} },
        { provide: AuditService, useValue: {} },
        { provide: TenantContext, useValue: {} },
        { provide: MfaService, useValue: {} },
        { provide: MfaChallengeService, useValue: {} },
        { provide: RateLimitService, useValue: {} },
      ],
    }).compile();
    return moduleRef.get(AuthService);
  }

  const membership = {
    userId: 'd0000000-0000-0000-0000-000000000001',
    organizationId: ORG,
    role: 'admin',
  } as OrganizationMembershipEntity;

  it.each([
    ['an ordinary password-only user', { platformRole: null }, null],
    ['a TOTP-authenticated user (carries amr)', { platformRole: null }, 'totp'],
    ['a platform operator (carries platform_role)', { platformRole: 'super_admin' }, 'totp'],
  ] as const)('a real human token for %s is REJECTED', async (_label, userFields, mfa) => {
    const user = { id: membership.userId, organizationId: ORG, ...userFields } as unknown as UserEntity;
    const token = (await authService()).issueAccessToken(user, membership, mfa);

    const claims = decodeSegment(token, 1);
    // Non-vacuity: this really is a human token from the real path, signed by the same key and
    // issuer the verifier trusts, for the same organization.
    expect(claims.token_use).toBe('user');
    expect(claims.aud).toEqual(['orqentra-api', 'orqentra-iam']);
    expect(claims.iss).toBe(ISSUER);
    expect(claims.org).toBe(ORG);
    expect(claims.role).toBe('admin');

    expect(ingestVerifier().verify(token)).toEqual({
      ok: false,
      rejection: ServiceTokenRejection.Audience,
    });
  });
});

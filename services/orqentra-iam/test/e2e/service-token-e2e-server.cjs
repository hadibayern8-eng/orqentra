/*
 * ITEM 12, S5a — THE DISPOSABLE END-TO-END IAM SERVER. Test harness only; never deployed.
 *
 * Serves the REAL POST /v1/auth/service-token from orqentra-iam's BUILT production modules
 * (dist/services/orqentra-iam/src): the real ServiceTokenController, the real ServicePrincipalService
 * with a REAL Argon2id verifier computed by IAM's own hashSecret, and a JwtService built from the
 * JwtModule options factory registered in the real AuthModule — the same key custody, algorithm and
 * issuer production uses. It applies IAM main.ts's own request pipeline: the /v1 prefix, the
 * ValidationPipe (whitelist + forbidNonWhitelisted) and the HttpExceptionFilter.
 *
 * ONE approved seam: the Redis rate limiter is a deterministic in-memory stub (it decides whether a token
 * is issued, never its content). A harness-only /v1/__e2e/human-token route mints a HUMAN token through
 * the real AuthService.issueAccessToken, so the E2E can prove ingest refuses it.
 *
 * Environment (from scripts/test-ingest-auth-e2e-harness.ps1): E2E_JWT_PRIVATE_KEY, E2E_JWT_PUBLIC_KEY,
 * E2E_JWT_ISSUER, E2E_SP_CLIENT_ID, E2E_SP_CLIENT_SECRET. Nothing secret is ever printed; the only stdout
 * line is `E2E_IAM_READY port=<n>`.
 */
'use strict';
require('reflect-metadata');
const path = require('node:path');
const { NestFactory } = require('@nestjs/core');
const common = require('@nestjs/common');
const { ConfigService } = require('@nestjs/config');
const { JwtModule, JwtService } = require('@nestjs/jwt');

const dist = path.join(__dirname, '..', '..', 'dist', 'services', 'orqentra-iam', 'src');
const load = (rel) => require(path.join(dist, rel));

const { AuthModule } = load('auth/auth.module.js');
const { AuthService } = load('auth/auth.service.js');
const { ServicePrincipalService } = load('auth/service-principal/service-principal.service.js');
const { ServiceTokenController } = load('auth/service-principal/service-token.controller.js');
const { RateLimitService } = load('redis/rate-limit.service.js');
const { hashSecret } = load('common/crypto/argon2-parameters.js');
const { HttpExceptionFilter } = load('common/filters/http-exception.filter.js');
const { UsersService } = load('users/users.service.js');
const { OrganizationsService } = load('organizations/organizations.service.js');
const { SessionFamilyRepository } = load('auth/repositories/session-family.repository.js');
const { MembershipsService } = load('memberships/memberships.service.js');
const { AuditService } = load('audit/audit.service.js');
const { TenantContext } = load('database/tenant-context.js');
const { MfaService } = load('mfa/mfa.service.js');
const { MfaChallengeService } = load('mfa/mfa-challenge.service.js');

function required(name) {
  const value = process.env[name];
  if (!value) throw new Error(`missing ${name}`);
  return value.replace(/\\n/g, '\n');
}

function configService(values) {
  return {
    getOrThrow: (key) => {
      if (values[key] === undefined) throw new Error(`missing ${key}`);
      return values[key];
    },
    get: (key, fallback) => (values[key] === undefined ? fallback : values[key]),
  };
}

/** The JwtService production constructs, from AuthModule's own registered JwtModule factory. */
function productionJwtService(values) {
  const imports = Reflect.getMetadata('imports', AuthModule);
  const jwtImports = imports.filter((m) => m && m.module === JwtModule);
  if (jwtImports.length !== 1) throw new Error('AuthModule JwtModule registration not found');
  const provider = (jwtImports[0].providers || []).find((p) => p.provide === 'JWT_MODULE_OPTIONS');
  const options = provider.useFactory(configService(values));
  if (options.signOptions.algorithm !== 'RS256') throw new Error('unexpected signing algorithm');
  return new JwtService(options);
}

/** The approved seam: a deterministic, always-permitting in-memory limiter. */
class InMemoryRateLimits {
  async check() {}
  async penalize() {}
  async reset() {}
  async enforce() {}
  async enforceAll() {}
}

class HumanTokenController {
  constructor(auth) {
    this.auth = auth;
  }
  issue(body) {
    const organizationId = body.organizationId;
    const user = { id: '0b1d0000-0000-4000-8000-00000000e2e1', organizationId, platformRole: null };
    const membership = { userId: user.id, organizationId, role: 'admin' };
    return { accessToken: this.auth.issueAccessToken(user, membership, null) };
  }
}
Reflect.decorate(
  [common.Post('human-token'), common.HttpCode(200)],
  HumanTokenController.prototype, 'issue',
  Object.getOwnPropertyDescriptor(HumanTokenController.prototype, 'issue'),
);
common.Body()(HumanTokenController.prototype, 'issue', 0);
common.Inject(AuthService)(HumanTokenController, undefined, 0);
common.Controller('__e2e')(HumanTokenController);

async function main() {
  const jwtValues = {
    JWT_PRIVATE_KEY: required('E2E_JWT_PRIVATE_KEY'),
    JWT_PUBLIC_KEY: required('E2E_JWT_PUBLIC_KEY'),
    JWT_ISSUER: required('E2E_JWT_ISSUER'),
  };
  const jwt = productionJwtService(jwtValues);
  const secretHash = await hashSecret(required('E2E_SP_CLIENT_SECRET'));
  const config = configService({
    ...jwtValues,
    SERVICE_PRINCIPAL_CLIENT_ID: required('E2E_SP_CLIENT_ID'),
    SERVICE_PRINCIPAL_SECRET_HASH: secretHash,
    SERVICE_TOKEN_EXPIRES_IN: 300,
    JWT_EXPIRES_IN: 900,
  });

  class E2eIamModule {}
  common.Module({
    controllers: [ServiceTokenController, HumanTokenController],
    providers: [
      ServicePrincipalService,
      AuthService,
      { provide: JwtService, useValue: jwt },
      { provide: ConfigService, useValue: config },
      { provide: RateLimitService, useValue: new InMemoryRateLimits() },
      { provide: UsersService, useValue: {} },
      { provide: OrganizationsService, useValue: {} },
      { provide: SessionFamilyRepository, useValue: {} },
      { provide: MembershipsService, useValue: {} },
      { provide: AuditService, useValue: {} },
      { provide: TenantContext, useValue: {} },
      { provide: MfaService, useValue: {} },
      { provide: MfaChallengeService, useValue: {} },
    ],
  })(E2eIamModule);

  const app = await NestFactory.create(E2eIamModule, { logger: ['error', 'warn', 'log'] });
  app.useGlobalPipes(new common.ValidationPipe({ whitelist: true, forbidNonWhitelisted: true, transform: true }));
  app.useGlobalFilters(new HttpExceptionFilter());
  app.setGlobalPrefix('v1');
  await app.listen(0, '127.0.0.1');
  process.stdout.write(`E2E_IAM_READY port=${app.getHttpServer().address().port}\n`);
}

main().catch(() => {
  process.stderr.write('E2E_IAM_FAILED\n');
  process.exit(1);
});

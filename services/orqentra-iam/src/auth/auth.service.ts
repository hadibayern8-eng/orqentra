import {
  ConflictException,
  Injectable,
  UnauthorizedException,
} from '@nestjs/common';
import { JwtService } from '@nestjs/jwt';
import { ConfigService } from '@nestjs/config';
import { randomBytes, randomUUID } from 'crypto';
import * as argon2 from 'argon2';
import type { JwtPayload } from './jwt/jwt-payload.interface.js';
import type { UserEntity } from '../users/entities/user.entity.js';
import { UsersService } from '../users/users.service.js';
import { OrganizationsService } from '../organizations/organizations.service.js';
import { SessionFamilyRepository } from './repositories/session-family.repository.js';
import { MembershipsService } from '../memberships/memberships.service.js';
import type { OrganizationMembershipEntity } from '../memberships/entities/organization-membership.entity.js';
import { AuditService } from '../audit/audit.service.js';
import type { AuditAction } from '../audit/audit.service.js';
import { TenantContext } from '../database/tenant-context.js';
import type { EntityManager } from 'typeorm';
import { ErrorCode } from '@orqentra/shared-types';
import type { LoginDto } from './dto/login.dto.js';
import type { RegisterOrgAdminDto } from './dto/register-org-admin.dto.js';

export interface AuthTokensResponse {
  accessToken: string;
  refreshToken: string;
  expiresIn: number;
}

export interface RequestMeta {
  ipAddress: string | null;
  userAgent: string | null;
}

// Argon2id parameters: 64 MiB memory, 3 iterations, 1 thread.
// Tuned for server-side auth latency (~300 ms on a 2-core VM).
const ARGON2_OPTIONS: argon2.Options & { raw?: false } = {
  type: argon2.argon2id,
  memoryCost: 65536,
  timeCost: 3,
  parallelism: 1,
};

@Injectable()
export class AuthService {
  constructor(
    private readonly jwtService: JwtService,
    private readonly config: ConfigService,
    private readonly usersService: UsersService,
    private readonly orgsService: OrganizationsService,
    private readonly sessionFamily: SessionFamilyRepository,
    private readonly memberships: MembershipsService,
    private readonly audit: AuditService,
    private readonly tenantContext: TenantContext,
  ) {}

  /**
   * Single choke point for access-token issuance: both login and refresh call this, so the
   * claim contract cannot drift between the two paths.
   *
   * <p>
   * org and role come from the VERIFIED membership, never from user.organizationId /
   * user.role. Those columns are transitional compatibility only — still written, no longer
   * trusted. Requiring the membership as an argument makes it impossible to issue a token
   * without having first proven membership.
   * </p>
   *
   * <p>
   * platform_role is included ONLY when the user actually holds it, and is read ONLY from
   * users.platform_role. Ordinary users get no such claim at all rather than a falsy value,
   * so a downstream policy can never be satisfied by an empty or default string. An
   * organization-level 'super_admin' role does NOT produce platform_role.
   * </p>
   */
  issueAccessToken(user: UserEntity, membership: OrganizationMembershipEntity): string {
    const payload: JwtPayload = {
      sub: user.id,
      org: membership.organizationId,
      role: membership.role,
      jti: randomUUID(),
    };
    if (user.platformRole === 'super_admin') {
      payload.platform_role = 'super_admin';
    }
    // issuer comes from JwtModule signOptions so it is identical on every issuance path.
    return this.jwtService.sign(payload, {
      expiresIn: this.config.get<number>('JWT_EXPIRES_IN', 900),
    });
  }

  /**
   * Turns a client-supplied organization SELECTOR into proven membership, or fails closed.
   *
   * The organizationId on a login request says which organization the caller wants; it is
   * never evidence that they belong to it. This is the only place that evidence is
   * established, and both login and refresh go through it.
   */
  private async requireActiveMembership(
    userId: string,
    organizationId: string,
    meta: RequestMeta,
    auditAction: Extract<AuditAction, 'auth.login.failure' | 'auth.token.refresh_denied'>,
    manager: EntityManager,
  ): Promise<OrganizationMembershipEntity> {
    const membership = await this.memberships.findActive(userId, organizationId, manager);
    if (!membership) {
      this.audit.write({
        organizationId,
        action: auditAction,
        resourceType: 'user',
        resourceId: userId,
        ipAddress: meta.ipAddress,
        changes: { reason: 'no_active_organization_membership' },
      });
      throw new UnauthorizedException({
        code: ErrorCode.AUTH_TOKEN_INVALID,
        message: 'Invalid credentials',
      });
    }
    return membership;
  }

  async registerOrgAdmin(
    dto: RegisterOrgAdminDto,
  ): Promise<{ userId: string; email: string }> {
    try {
      await this.orgsService.assertActive(dto.organizationId);
    } catch (err) {
      this.audit.write({
        organizationId: dto.organizationId,
        action: 'auth.register.failure',
        resourceType: 'organization',
        resourceId: dto.organizationId,
        changes: { reason: 'org_not_found_or_suspended' },
      });
      throw err;
    }

    // The password hash is computed outside the transaction on purpose: Argon2id at 64 MiB takes
    // roughly 300 ms, and holding a database transaction open across it would pin a pooled
    // connection for the duration under no benefit.
    const passwordHash = await argon2.hash(dto.password, ARGON2_OPTIONS);

    // One transaction, one tenant context, both writes.
    //
    // `users` and `organization_memberships` are both under RLS, so they must run on a connection
    // that has declared its organization. That requirement resolves the split-write debt recorded
    // in Batch A as a side effect: the admin check, the user insert and the membership insert are
    // now genuinely atomic, so a failed membership write can no longer leave a user who exists but
    // cannot authenticate. createMembership stays idempotent on (user_id, organization_id)
    // regardless, because a retried registration should repair rather than duplicate.
    const user = await this.tenantContext.runInOrganization(dto.organizationId, async (manager) => {
      const existingAdmin = await this.usersService.findAdminByOrg(dto.organizationId, manager);
      if (existingAdmin) {
        this.audit.write({
          organizationId: dto.organizationId,
          action: 'auth.register.failure',
          resourceType: 'organization',
          resourceId: dto.organizationId,
          changes: { reason: 'admin_already_exists' },
        });
        throw new ConflictException({
          code: ErrorCode.IDEMPOTENCY_KEY_CONFLICT,
          message: 'Organization already has an admin account',
        });
      }

      const created = await this.usersService.createUser(
        {
          organizationId: dto.organizationId,
          email: dto.email.toLowerCase(),
          passwordHash,
          role: 'admin',
        },
        manager,
      );

      // Membership — not users.organization_id — is what login requires. Without this the freshly
      // registered admin could not authenticate at all.
      await this.memberships.createMembership(created.id, dto.organizationId, 'admin', manager);

      return created;
    });

    this.audit.write({
      organizationId: dto.organizationId,
      action: 'auth.register.org_admin',
      resourceType: 'user',
      resourceId: user.id,
      actorUserId: user.id,
    });

    return { userId: user.id, email: user.email };
  }

  /**
   * <p>
   * The whole flow runs inside ONE transaction carrying the tenant context, because every table
   * it touches is under row-level security and TypeORM would otherwise hand each query a
   * different pooled connection — one that never declared an organization and therefore sees
   * nothing. `organizations` is the exception: it has no RLS, so assertActive can run first,
   * outside.
   * </p>
   *
   * <p>
   * Setting the context from the client-supplied organizationId is not the same as trusting it.
   * RLS context only narrows: naming an organization the caller does not belong to makes their
   * own user and membership rows invisible and the login fails. The database now enforces the
   * boundary that previously rested solely on the repositories' WHERE clauses.
   * </p>
   */
  async login(dto: LoginDto, meta: RequestMeta): Promise<AuthTokensResponse> {
    await this.orgsService.assertActive(dto.organizationId);

    return this.tenantContext.runInOrganization(dto.organizationId, (manager) =>
      this.loginInTenant(dto, meta, manager),
    );
  }

  private async loginInTenant(
    dto: LoginDto,
    meta: RequestMeta,
    manager: EntityManager,
  ): Promise<AuthTokensResponse> {
    let user: UserEntity & { passwordHash: string | null };
    try {
      user = await this.usersService.findByEmailWithCredentials(
        dto.email,
        dto.organizationId,
        manager,
      );
    } catch {
      this.audit.write({
        organizationId: dto.organizationId,
        action: 'auth.login.failure',
        resourceType: 'user',
        resourceId: dto.email.toLowerCase(),
        ipAddress: meta.ipAddress,
        changes: { reason: 'user_not_found' },
      });
      throw new UnauthorizedException({
        code: ErrorCode.AUTH_TOKEN_INVALID,
        message: 'Invalid credentials',
      });
    }

    if (user.deactivatedAt !== null) {
      this.audit.write({
        organizationId: dto.organizationId,
        action: 'auth.login.failure',
        resourceType: 'user',
        resourceId: user.id,
        ipAddress: meta.ipAddress,
        changes: { reason: 'account_deactivated' },
      });
      throw new UnauthorizedException({
        code: ErrorCode.AUTH_TOKEN_INVALID,
        message: 'Invalid credentials',
      });
    }

    if (!user.passwordHash) {
      this.audit.write({
        organizationId: dto.organizationId,
        action: 'auth.login.failure',
        resourceType: 'user',
        resourceId: user.id,
        ipAddress: meta.ipAddress,
        changes: { reason: 'sso_only_account' },
      });
      throw new UnauthorizedException({
        code: ErrorCode.AUTH_TOKEN_INVALID,
        message: 'Invalid credentials',
      });
    }

    const validPassword = await argon2.verify(user.passwordHash, dto.password);
    if (!validPassword) {
      this.audit.write({
        organizationId: dto.organizationId,
        action: 'auth.login.failure',
        resourceType: 'user',
        resourceId: user.id,
        ipAddress: meta.ipAddress,
        changes: { reason: 'wrong_password' },
      });
      throw new UnauthorizedException({
        code: ErrorCode.AUTH_TOKEN_INVALID,
        message: 'Invalid credentials',
      });
    }

    // Password proven. The organization is still only a SELECTOR at this point — membership
    // is what authorizes the tenant claim, and it is checked after the password so a failed
    // membership check cannot be used to probe which organizations a user belongs to.
    const membership = await this.requireActiveMembership(
      user.id,
      dto.organizationId,
      meta,
      'auth.login.failure',
      manager,
    );

    const accessToken = this.issueAccessToken(user, membership);
    const { rawToken } = await this.createSession(user, membership, meta, manager);

    this.audit.write({
      organizationId: dto.organizationId,
      action: 'auth.login.success',
      resourceType: 'user',
      resourceId: user.id,
      actorUserId: user.id,
      ipAddress: meta.ipAddress,
    });

    return {
      accessToken,
      refreshToken: rawToken,
      expiresIn: this.config.get<number>('JWT_EXPIRES_IN', 900),
    };
  }


  /**
   * Exchanges a refresh token for a new access token, rotating the refresh token.
   *
   * All of the security-critical work happens inside one transaction in
   * SessionFamilyRepository.rotate: locking the token row, replay detection, expiry checks,
   * secret verification, the account/membership re-check, and appending the successor. The
   * previous implementation did revoke-then-create as two independent statements, which let two
   * concurrent refreshes each mint a descendant from the same token.
   *
   * Every failure mode returns the same generic 401. The caller learns nothing about whether the
   * selector existed, whether the family was revoked, or why.
   */
  async refresh(rawToken: string, meta: RequestMeta): Promise<AuthTokensResponse> {
    const parsed = this.parseRefreshToken(rawToken);
    if (!parsed) throw this.invalidRefresh();

    const { selector, rawSecret } = parsed;
    const nextSelector = randomUUID();
    const nextSecret = randomBytes(32).toString('hex');
    const nextTokenHash = await argon2.hash(nextSecret, ARGON2_OPTIONS);

    // Captured from inside the transaction so the issued token reflects exactly the state the
    // rotation validated against, not a re-read afterwards.
    let issuingUser: UserEntity | null = null;
    let issuingMembership: OrganizationMembershipEntity | null = null;

    const result = await this.sessionFamily.rotate({
      selector,
      now: new Date(),
      idleTimeoutMs: this.idleTimeoutMs(),
      verifySecret: (storedHash) => argon2.verify(storedHash, rawSecret),
      // Runs inside rotate()'s transaction, which has already entered the resolved organization's
      // RLS context — so these lookups are tenant-scoped by the database, not merely by their
      // WHERE clauses.
      authorize: async (family, manager) => {
        const user = await this.usersService.findById(
          family.userId,
          family.organizationId,
          manager,
        );

        // findById does not itself reject a deactivated account, so this check is what makes
        // deactivation actually end a session rather than merely block new logins.
        if (user.deactivatedAt !== null) {
          return { ok: false as const, reason: 'account_deactivated' as const };
        }

        const membership = await this.memberships.findActive(
          user.id,
          family.organizationId,
          manager,
        );
        if (!membership) {
          return { ok: false as const, reason: 'membership_revoked' as const };
        }

        issuingUser = user;
        issuingMembership = membership;
        return { ok: true as const };
      },
      nextSelector,
      nextTokenHash,
    });

    if (!result.ok) {
      // Replay is the one failure that is a security EVENT rather than a rejected request: the
      // family has already been revoked by rotate(), including the legitimate descendant.
      const action: AuditAction =
        result.failure === 'token_replayed' ? 'auth.token.replay_detected' : 'auth.token.refresh_denied';

      // Both ids are required: organizationId is a uuid column, so a placeholder string would
      // make the INSERT fail and — because audit writes are fire-and-forget — silently discard
      // the evidence for a replay. Revocation itself does not depend on this succeeding.
      if (result.sessionId && result.organizationId) {
        this.audit.write({
          organizationId: result.organizationId,
          action,
          resourceType: 'session',
          resourceId: result.sessionId,
          ipAddress: meta.ipAddress,
          changes: { reason: result.failure },
        });
      }
      throw this.invalidRefresh();
    }

    // Non-null by construction: rotate() only reports success after authorize() succeeded.
    const user = issuingUser as unknown as UserEntity;
    const membership = issuingMembership as unknown as OrganizationMembershipEntity;

    const accessToken = this.issueAccessToken(user, membership);

    this.audit.write({
      organizationId: result.family.organizationId,
      action: 'auth.token.refreshed',
      resourceType: 'session',
      resourceId: result.family.sessionId,
      actorUserId: user.id,
      ipAddress: meta.ipAddress,
    });

    return {
      accessToken,
      refreshToken: `${nextSelector}.${nextSecret}`,
      expiresIn: this.config.get<number>('JWT_EXPIRES_IN', 900),
    };
  }

  /**
   * Revokes the caller's entire session family.
   *
   * Family revocation in the database is what actually ends the session; clearing the browser
   * cookie alone would leave every issued refresh token usable. History rows are marked, never
   * deleted, so the family stays auditable.
   *
   * Stays silent on every failure path to avoid turning logout into a session-existence oracle.
   */
  async logout(rawToken: string, organizationId: string): Promise<void> {
    const parsed = this.parseRefreshToken(rawToken);
    if (!parsed) return;

    // Same bootstrap as refresh, and deliberately the same resolver: logout also starts from a
    // bare selector, so it needs the organization before RLS will reveal the token row. A second
    // mechanism here would be a second thing to get wrong.
    const resolvedOrg = await this.tenantContext.resolveSelectorOrganization(parsed.selector);
    if (!resolvedOrg) return;

    // Tenant isolation, checked BEFORE entering the context: a token belonging to another
    // organization must never revoke this caller's session, and the caller's authenticated org
    // claim — not the bootstrap value — is what decides that.
    if (resolvedOrg !== organizationId) {
      this.audit.write({
        organizationId,
        action: 'auth.login.failure',
        resourceType: 'session',
        resourceId: 'cross_org',
        changes: { reason: 'cross_org_logout_attempt' },
      });
      return;
    }

    const revokedSessionId = await this.tenantContext.runInOrganization(
      organizationId,
      async (manager) => {
        const token = await this.sessionFamily.findTokenForLogout(parsed.selector, manager);
        if (!token) return null;

        // Defence in depth: RLS already restricted the read to this organization, so a row from
        // another tenant cannot appear here. Kept because the check costs nothing and the
        // consequence of it ever being wrong is one tenant ending another's session.
        if (token.organizationId !== organizationId) return null;

        if (!(await argon2.verify(token.tokenHash, parsed.rawSecret))) return null;

        await this.sessionFamily.revokeFamily(token.sessionId, 'logout', manager);
        return token.sessionId;
      },
    );

    // Silent on every failure path: logout must not become a session-existence oracle.
    if (!revokedSessionId) return;

    this.audit.write({
      organizationId,
      action: 'auth.logout',
      resourceType: 'session',
      resourceId: revokedSessionId,
    });
  }

  /**
   * Creates a new session family and its first refresh token.
   *
   * The family is bound to the VERIFIED membership's organization, never to
   * user.organizationId, so a session can never contradict the membership that authorized it.
   */
  private async createSession(
    user: UserEntity,
    membership: OrganizationMembershipEntity,
    meta: RequestMeta,
    manager: EntityManager,
  ): Promise<{ rawToken: string; sessionId: string }> {
    const selector = randomUUID();
    const rawSecret = randomBytes(32).toString('hex');
    const tokenHash = await argon2.hash(rawSecret, ARGON2_OPTIONS);

    // Absolute ceiling, fixed at login. Refresh advances last_activity_at but never this.
    const absoluteExpiresAt = new Date(
      Date.now() + this.config.get<number>('REFRESH_TOKEN_EXPIRES_DAYS', 7) * 86_400_000,
    );

    const sessionId = await this.sessionFamily.createFamily(
      {
        userId: user.id,
        organizationId: membership.organizationId,
        selector,
        tokenHash,
        absoluteExpiresAt,
        ipAddress: meta.ipAddress,
        userAgent: meta.userAgent,
      },
      manager,
    );

    // Format: {selector}.{secret}
    //   selector = non-secret lookup value for one refresh-token-history row
    //   secret   = CSPRNG material, stored only as an Argon2id verifier
    return { rawToken: `${selector}.${rawSecret}`, sessionId };
  }

  /** Idle window in milliseconds. See REFRESH_IDLE_TIMEOUT_MINUTES in iam.config.ts. */
  private idleTimeoutMs(): number {
    return this.config.get<number>('REFRESH_IDLE_TIMEOUT_MINUTES', 720) * 60_000;
  }

  /** One shape for every refresh failure, so nothing leaks through the error contract. */
  private invalidRefresh(): UnauthorizedException {
    return new UnauthorizedException({
      code: ErrorCode.AUTH_REFRESH_INVALID,
      message: 'Invalid refresh token',
    });
  }

  private parseRefreshToken(rawToken: string): { selector: string; rawSecret: string } | null {
    const dotIndex = rawToken.indexOf('.');
    if (dotIndex < 1 || dotIndex === rawToken.length - 1) return null;
    return {
      selector: rawToken.substring(0, dotIndex),
      rawSecret: rawToken.substring(dotIndex + 1),
    };
  }
}

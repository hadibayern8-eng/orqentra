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
import { UserSessionsRepository } from './repositories/user-sessions.repository.js';
import { MembershipsService } from '../memberships/memberships.service.js';
import type { OrganizationMembershipEntity } from '../memberships/entities/organization-membership.entity.js';
import { AuditService } from '../audit/audit.service.js';
import type { AuditAction } from '../audit/audit.service.js';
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
    private readonly sessionsRepo: UserSessionsRepository,
    private readonly memberships: MembershipsService,
    private readonly audit: AuditService,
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
  ): Promise<OrganizationMembershipEntity> {
    const membership = await this.memberships.findActive(userId, organizationId);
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

    const existingAdmin = await this.usersService.findAdminByOrg(dto.organizationId);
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

    const passwordHash = await argon2.hash(dto.password, ARGON2_OPTIONS);

    const user = await this.usersService.createUser({
      organizationId: dto.organizationId,
      email: dto.email.toLowerCase(),
      passwordHash,
      role: 'admin',
    });

    // Membership is created immediately after the user, because membership — not
    // users.organization_id — is what login now requires. Without this the freshly
    // registered admin would be unable to authenticate.
    //
    // Ordering matters: the user must exist before the membership can reference it. If the
    // membership write fails the user row remains without a membership, so createMembership
    // is idempotent on (user_id, organization_id) and a retried registration repairs the
    // state rather than creating a duplicate. A single enclosing transaction is the better
    // answer and is noted as follow-up work; it needs a shared QueryRunner across
    // UsersService and MembershipsService, which is a wider refactor than this batch.
    await this.memberships.createMembership(user.id, dto.organizationId, 'admin');

    this.audit.write({
      organizationId: dto.organizationId,
      action: 'auth.register.org_admin',
      resourceType: 'user',
      resourceId: user.id,
      actorUserId: user.id,
    });

    return { userId: user.id, email: user.email };
  }

  async login(dto: LoginDto, meta: RequestMeta): Promise<AuthTokensResponse> {
    await this.orgsService.assertActive(dto.organizationId);

    let user: UserEntity & { passwordHash: string | null };
    try {
      user = await this.usersService.findByEmailWithCredentials(
        dto.email,
        dto.organizationId,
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
    );

    const accessToken = this.issueAccessToken(user, membership);
    const { rawToken } = await this.createSession(user, membership, meta);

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

  async refresh(rawToken: string, meta: RequestMeta): Promise<AuthTokensResponse> {
    const parsed = this.parseRefreshToken(rawToken);
    if (!parsed) {
      throw new UnauthorizedException({
        code: ErrorCode.AUTH_REFRESH_INVALID,
        message: 'Invalid refresh token',
      });
    }

    const { sessionId, rawSecret } = parsed;

    const session = await this.sessionsRepo.findActiveById(sessionId);
    if (!session) {
      throw new UnauthorizedException({
        code: ErrorCode.AUTH_REFRESH_INVALID,
        message: 'Invalid refresh token',
      });
    }

    const valid = await argon2.verify(session.refreshTokenHash, rawSecret);
    if (!valid) {
      this.audit.write({
        organizationId: session.organizationId,
        action: 'auth.login.failure',
        resourceType: 'session',
        resourceId: session.id,
        ipAddress: meta.ipAddress,
        changes: { reason: 'refresh_token_hash_mismatch' },
      });
      throw new UnauthorizedException({
        code: ErrorCode.AUTH_REFRESH_INVALID,
        message: 'Invalid refresh token',
      });
    }

    // Re-check authority BEFORE issuing anything. findById does not itself reject a
    // deactivated account, so refresh previously let a deactivated user keep access
    // indefinitely — deactivation did not actually end a session. Both conditions below are
    // re-read from current state on every refresh rather than trusted from the session row.
    const user = await this.usersService.findById(session.userId, session.organizationId);

    if (user.deactivatedAt !== null) {
      this.audit.write({
        organizationId: session.organizationId,
        action: 'auth.token.refresh_denied',
        resourceType: 'session',
        resourceId: session.id,
        actorUserId: user.id,
        ipAddress: meta.ipAddress,
        changes: { reason: 'account_deactivated' },
      });
      // Revoke the session too: a deactivated account must not retain a usable refresh token.
      await this.sessionsRepo.revoke(session.id);
      throw new UnauthorizedException({
        code: ErrorCode.AUTH_REFRESH_INVALID,
        message: 'Invalid refresh token',
      });
    }

    // Membership may have been revoked, or its role changed, since the token was issued.
    // Re-reading it here is what makes those changes take effect within one token lifetime
    // instead of never.
    const membership = await this.requireActiveMembership(
      user.id,
      session.organizationId,
      meta,
      'auth.token.refresh_denied',
    );

    // Rotate: revoke old session before issuing new one.
    await this.sessionsRepo.revoke(session.id);
    const accessToken = this.issueAccessToken(user, membership);
    const { rawToken: newRawToken } = await this.createSession(user, membership, meta);

    this.audit.write({
      organizationId: session.organizationId,
      action: 'auth.token.refreshed',
      resourceType: 'session',
      resourceId: session.id,
      actorUserId: user.id,
      ipAddress: meta.ipAddress,
    });

    return {
      accessToken,
      refreshToken: newRawToken,
      expiresIn: this.config.get<number>('JWT_EXPIRES_IN', 900),
    };
  }

  async logout(rawToken: string, organizationId: string): Promise<void> {
    const parsed = this.parseRefreshToken(rawToken);
    if (!parsed) {
      return; // Malformed token — silently succeed to avoid oracle
    }

    const { sessionId, rawSecret } = parsed;

    const session = await this.sessionsRepo.findActiveById(sessionId);
    if (!session) {
      return; // Already revoked/expired — silently succeed
    }

    // Org isolation: prevent cross-tenant session revocation.
    if (session.organizationId !== organizationId) {
      this.audit.write({
        organizationId,
        action: 'auth.login.failure',
        resourceType: 'session',
        resourceId: sessionId,
        changes: { reason: 'cross_org_logout_attempt' },
      });
      return; // Silently succeed — don't leak whether the session exists
    }

    const valid = await argon2.verify(session.refreshTokenHash, rawSecret);
    if (!valid) {
      return; // Hash mismatch — silently succeed
    }

    await this.sessionsRepo.revoke(session.id);

    this.audit.write({
      organizationId,
      action: 'auth.logout',
      resourceType: 'session',
      resourceId: session.id,
      actorUserId: session.userId,
    });
  }

  /**
   * The session is bound to the VERIFIED membership's organization, not to
   * user.organizationId, so a session can never outlive or contradict the membership that
   * authorized it.
   */
  private async createSession(
    user: UserEntity,
    membership: OrganizationMembershipEntity,
    meta: RequestMeta,
  ): Promise<{ rawToken: string; sessionId: string }> {
    const rawSecret = randomBytes(32).toString('hex');
    const refreshTokenHash = await argon2.hash(rawSecret, ARGON2_OPTIONS);

    const expiresAt = new Date(
      Date.now() +
        this.config.get<number>('REFRESH_TOKEN_EXPIRES_DAYS', 7) * 86_400_000,
    );

    const session = await this.sessionsRepo.create({
      userId: user.id,
      organizationId: membership.organizationId,
      refreshTokenHash,
      expiresAt,
      ipAddress: meta.ipAddress,
      userAgent: meta.userAgent,
    });

    // Format: {sessionId}.{rawSecret}
    // sessionId  = public UUID selector, used for DB lookup
    // rawSecret  = secret verifier, verified via Argon2id, never stored as-is
    const rawToken = `${session.id}.${rawSecret}`;
    return { rawToken, sessionId: session.id };
  }

  private parseRefreshToken(
    rawToken: string,
  ): { sessionId: string; rawSecret: string } | null {
    const dotIndex = rawToken.indexOf('.');
    if (dotIndex < 1 || dotIndex === rawToken.length - 1) {
      return null;
    }
    return {
      sessionId: rawToken.substring(0, dotIndex),
      rawSecret: rawToken.substring(dotIndex + 1),
    };
  }
}

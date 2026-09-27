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
import { HUMAN_TOKEN_AUDIENCES, TokenUse } from './jwt/jwt-payload.interface.js';
import { ARGON2_OPTIONS } from '../common/crypto/argon2-parameters.js';
import type { UserEntity } from '../users/entities/user.entity.js';
import { UsersService } from '../users/users.service.js';
import { OrganizationsService } from '../organizations/organizations.service.js';
import { SessionFamilyRepository } from './repositories/session-family.repository.js';
import { MembershipsService } from '../memberships/memberships.service.js';
import type { OrganizationMembershipEntity } from '../memberships/entities/organization-membership.entity.js';
import { AuditService } from '../audit/audit.service.js';
import type { AuditAction } from '../audit/audit.service.js';
import { TenantContext } from '../database/tenant-context.js';
import { amrFor, amrForSession } from '../mfa/mfa-assurance.js';
import type { MfaMethod } from '../mfa/mfa-assurance.js';
import { MfaService } from '../mfa/mfa.service.js';
import { MfaChallengeService } from '../mfa/mfa-challenge.service.js';
import { RateLimits, RateLimitService } from '../redis/rate-limit.service.js';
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

/**
 * Request context for the authentication entry points, which additionally throttle.
 *
 * <p>
 * {@code clientIp} is separate from {@code ipAddress} on purpose. {@code ipAddress} is descriptive
 * — it is recorded on the session row and in audit rows, and being wrong there is a reporting
 * defect. {@code clientIp} is a SECURITY IDENTITY: it decides whose rate-limit bucket an attempt
 * is charged to, and being wrong there means an attacker chooses their own bucket. Keeping them as
 * two fields means the security-bearing one has a single, auditable origin —
 * {@link RateLimitService.clientIp}, which reads the socket and ignores every forwarded header.
 * </p>
 */
export interface LoginRequestMeta extends RequestMeta {
  clientIp: string;
}

/**
 * The outcome of a password submission.
 *
 * <p>
 * A discriminated union rather than a nullable-field object, so that "MFA is required" cannot be
 * confused with "authenticated, with an empty token". The MFA arm has NO token fields at all — not
 * null ones — which means a caller that forgets to check {@code outcome} fails to compile rather
 * than serialising {@code accessToken: null} to the client.
 * </p>
 */
export type LoginResult =
  | { outcome: 'authenticated'; accessToken: string; refreshToken: string; expiresIn: number }
  | { outcome: 'mfa_required'; challengeToken: string; expiresIn: number };

/** What the password leg decided, before any Redis work happens. */
type LoginDecision =
  | { kind: 'authenticated'; tokens: AuthTokensResponse }
  | { kind: 'mfa_required'; userId: string };

// Argon2id parameters now live in common/crypto/argon2-parameters.ts so the service-principal
// verifier shares ONE definition with the password and refresh-token verifiers. The values are
// unchanged, which is what keeps every stored hash valid.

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
    private readonly mfa: MfaService,
    private readonly challenges: MfaChallengeService,
    private readonly rateLimits: RateLimitService,
  ) {}

  /**
   * One prepared Argon2id hash, used to make failed logins cost what successful ones cost.
   *
   * Computed ONCE, lazily, from bytes nobody has ever seen — not per request, which would be a
   * self-inflicted denial of service at 64 MiB a time, and not a checked-in constant, which would
   * be a fixed value in source that reviewers would reasonably mistake for a credential.
   *
   * It is not secret material: knowing it authenticates nothing, because no account's password is
   * its preimage and the verification result is discarded. Its only job is to consume the same work
   * a real verification would.
   */
  private dummyPasswordHash: Promise<string> | null = null;

  private getDummyPasswordHash(): Promise<string> {
    this.dummyPasswordHash ??= argon2.hash(randomBytes(32).toString('hex'), ARGON2_OPTIONS);
    return this.dummyPasswordHash;
  }

  /**
   * Spend one password verification on a path that has no real hash to check against.
   *
   * Called on exactly the paths that used to return early — unresolved company, unknown user,
   * deactivated account, SSO-only account — so that every credential failure performs one Argon2id
   * verification and only one. The result is deliberately ignored and can never authenticate.
   */
  private async burnPasswordVerification(submittedPassword: string): Promise<void> {
    try {
      await argon2.verify(await this.getDummyPasswordHash(), submittedPassword);
    } catch {
      // A malformed submission must not turn a generic 401 into a 500.
    }
  }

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
  issueAccessToken(
    user: UserEntity,
    membership: OrganizationMembershipEntity,
    /**
     * How the SESSION this token belongs to was authenticated. Required, not optional: a default
     * here would silently mint password-only assurance for an MFA session, and the compiler
     * forcing every call site to state it is the point.
     */
    mfaMethod: MfaMethod | null,
    /**
     * Where mfaMethod came from. 'session' means authoritative persisted state, where an
     * unrecognised value must fail closed rather than degrade — see amrForSession.
     */
    source: 'login' | 'session' = 'login',
  ): string {
    const payload: JwtPayload = {
      sub: user.id,
      org: membership.organizationId,
      role: membership.role,
      // The principal CLASS, as a literal. A resource server rejects a mismatch during
      // authentication, so an ingest service token can never reach a human route.
      token_use: TokenUse.User,
      jti: randomUUID(),
    };
    if (user.platformRole === 'super_admin') {
      payload.platform_role = 'super_admin';
    }

    const amr = source === 'session' ? amrForSession(mfaMethod) : amrFor(mfaMethod);
    if (amr) payload.amr = amr;
    // issuer comes from JwtModule signOptions so it is identical on every issuance path.
    //
    // AUDIENCE IS PER-CALL, NOT IN signOptions, AND THAT IS THE POINT. A default audience on the
    // shared signer would be inherited by the service-principal path, which mints for a different
    // recipient entirely. Each issuance path states its own recipients, so neither can acquire the
    // other's by omission.
    return this.jwtService.sign(payload, {
      expiresIn: this.config.get<number>('JWT_EXPIRES_IN', 900),
      audience: [...HUMAN_TOKEN_AUDIENCES],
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
  async login(dto: LoginDto, meta: LoginRequestMeta): Promise<LoginResult> {
    // Throttling comes FIRST — before the organization is checked, before the user is looked up,
    // before Argon2 runs. Two reasons, and the second is the important one:
    //
    //   1. Argon2id at 64 MiB is expensive by design. Charging the buckets first means an
    //      unauthenticated flood cannot make the service do that work an unbounded number of times.
    //   2. Every attempt is charged to the same bucket whether the organization exists, the user
    //      exists, or the password was right. Throttling only after proving the account exists
    //      would make the throttle itself an existence oracle — the very disclosure the generic
    //      401 elsewhere in this method exists to prevent.
    //
    // Both buckets are always charged, so exhausting one cannot suppress the other.
    await this.rateLimits.enforceAll([
      {
        // Keyed on the email ALONE. The company name is now caller-composed free text, so including
        // it would let an attacker win a fresh budget for the same account simply by varying it.
        rule: RateLimits.PASSWORD_PER_ACCOUNT,
        identity: RateLimitService.loginAccountIdentity(dto.email),
      },
      { rule: RateLimits.PASSWORD_PER_IP, identity: meta.clientIp },
    ]);

    // ── Company name → exactly one active organization, or nothing ────────────────────────────
    //
    // Returns null for "no such company", "that name is ambiguous" and "that company is suspended"
    // alike, and all three are answered here with the SAME generic credential failure a wrong
    // password produces. The distinction used to be visible: an unknown organization returned 404
    // ORG_NOT_FOUND and a suspended one 404 ORG_SUSPENDED, against 401 for bad credentials. That was
    // survivable while the field held an unguessable UUID; a company NAME is guessable, so keeping
    // it would have turned this endpoint into a customer directory — ask it a name, read the status
    // code, learn whether that company is an Orqentra tenant.
    //
    // The dummy verification below is what stops the same answer leaking through timing instead.
    const organization = await this.orgsService.resolveActiveByCompanyName(dto.companyName);
    if (!organization) {
      await this.burnPasswordVerification(dto.password);
      // No audit row: audit_log is tenant-scoped and there is no tenant to attribute this to.
      // Writing the submitted string somewhere tenant-less would also make the audit trail itself
      // an enumeration source for names that are not ours.
      throw new UnauthorizedException({
        code: ErrorCode.AUTH_TOKEN_INVALID,
        message: 'Invalid credentials',
      });
    }
    const organizationId = organization.id;

    const decision = await this.tenantContext.runInOrganization(organizationId, (manager) =>
      this.loginInTenant(dto, organizationId, meta, manager),
    );

    if (decision.kind === 'authenticated') {
      return { outcome: 'authenticated', ...decision.tokens };
    }

    // ── MFA required ──────────────────────────────────────────────────────────────────────────
    //
    // The password proved factor ONE. Nothing that constitutes a session is created here: no
    // user_sessions row, no session_refresh_tokens row, no access JWT, and — because this arm of
    // the union has no refreshToken — no way for the controller to set a refresh cookie either.
    // The only artefact is a short-lived pointer to server-side state.
    //
    // The challenge is created OUTSIDE the tenant transaction deliberately. Redis is a different
    // system on the other side of the network; holding a PostgreSQL transaction open across that
    // round trip would pin a pooled connection to an unrelated dependency's latency.
    await this.rateLimits.enforce(
      RateLimits.CHALLENGE_CREATE,
      RateLimitService.loginAccountIdentity(dto.email),
    );

    // The RESOLVED organization, never the submitted name. The challenge binds the tenant
    // server-side, which is why the verify leg needs no organization input and cannot be replayed
    // against a different tenant.
    const challenge = await this.challenges.create(decision.userId, organizationId);

    this.audit.write({
      organizationId,
      action: 'auth.mfa.challenge.issued',
      resourceType: 'user',
      resourceId: decision.userId,
      actorUserId: decision.userId,
      ipAddress: meta.ipAddress,
    });

    return {
      outcome: 'mfa_required',
      challengeToken: challenge.rawToken,
      expiresIn: challenge.expiresIn,
    };
  }

  private async loginInTenant(
    dto: LoginDto,
    organizationId: string,
    meta: RequestMeta,
    manager: EntityManager,
  ): Promise<LoginDecision> {
    let user: UserEntity & { passwordHash: string | null };
    try {
      user = await this.usersService.findByEmailWithCredentials(dto.email, organizationId, manager);
    } catch {
      // One Argon2id verification on this path too. Returning here without hashing made "no such
      // user" hundreds of milliseconds faster than "wrong password" — a timing oracle that a
      // guessable company name would have made worth exploiting.
      await this.burnPasswordVerification(dto.password);
      this.audit.write({
        organizationId,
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
      await this.burnPasswordVerification(dto.password);
      this.audit.write({
        organizationId,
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
      await this.burnPasswordVerification(dto.password);
      this.audit.write({
        organizationId,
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
        organizationId,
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
      organizationId,
      meta,
      'auth.login.failure',
      manager,
    );

    // Whether a second factor is required is decided by the FACTOR TABLE, read here inside the
    // tenant transaction. Not by users.mfa_enabled, which is a denormalised display flag: if the
    // two ever drifted, trusting the flag would either lock out a user with no factor or — far
    // worse — skip the second factor for a user who has one.
    const factor = await this.mfa.findActiveFactor(manager, user.id);
    if (factor) {
      // Stop here. No token, no session, no audit 'login.success' — because the login has not
      // succeeded. The caller creates the challenge; see login().
      return { kind: 'mfa_required', userId: user.id };
    }

    // Password-only session: no second factor was presented, so the assurance is explicitly
    // null rather than defaulted. An account with an active factor never reaches this line.
    const tokens = await this.issueAuthenticatedSession(user, membership, meta, manager, null);

    // MANDATORY, and inside the SAME transaction as the session it describes.
    //
    // A successful authentication that leaves no evidence is not an acceptable outcome: it is
    // precisely the event an investigation needs, and an audit outage must not be able to mint
    // untraceable sessions. If this INSERT fails the whole transaction rolls back and no session
    // exists — the user sees an error and retries, which is the safe direction.
    await this.audit.writeInTransaction(manager, {
      organizationId,
      action: 'auth.login.success',
      resourceType: 'user',
      resourceId: user.id,
      actorUserId: user.id,
      ipAddress: meta.ipAddress,
    });

    return { kind: 'authenticated', tokens };
  }

  /**
   * Mints a complete authenticated session: an access token plus a fresh refresh family.
   *
   * <p>
   * The ONE place a session comes into existence, reached by password-only login and by MFA
   * completion alike. Both legs therefore agree on expiry, on family construction, and — the part
   * that matters — on recording how the session was authenticated: {@code mfaMethod} is written to
   * the session row and stamped into the token's {@code amr} from the same argument, in the same
   * call, so the two can never disagree.
   * </p>
   *
   * <p>
   * Must run inside a transaction that has already entered the organization's RLS context, since
   * both inserts are under FORCE ROW LEVEL SECURITY.
   * </p>
   */
  async issueAuthenticatedSession(
    user: UserEntity,
    membership: OrganizationMembershipEntity,
    meta: RequestMeta,
    manager: EntityManager,
    mfaMethod: MfaMethod | null,
  ): Promise<AuthTokensResponse> {
    // 'login' — this is a freshly completed authentication, so the assurance is known-good by
    // construction rather than read back from storage. Refresh uses 'session' instead.
    const accessToken = this.issueAccessToken(user, membership, mfaMethod, 'login');
    const { rawToken } = await this.createSession(user, membership, meta, manager, mfaMethod);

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

    // Assurance is read from the SESSION, not recomputed from the user's current factor and
    // never taken from the client. 'session' selects the fail-closed mapper: an unrecognised
    // persisted value raises rather than quietly downgrading the token to password-only.
    const accessToken = this.issueAccessToken(
      user,
      membership,
      result.family.mfaMethod,
      'session',
    );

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
    /** How this session was authenticated. No default: every caller states it explicitly. */
    mfaMethod: MfaMethod | null,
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
        mfaMethod,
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

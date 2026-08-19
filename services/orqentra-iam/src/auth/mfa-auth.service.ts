import { Injectable, UnauthorizedException } from '@nestjs/common';
import * as argon2 from 'argon2';
import type { EntityManager } from 'typeorm';
import { ErrorCode } from '@orqentra/shared-types';
import { AuditService } from '../audit/audit.service.js';
import { TenantContext } from '../database/tenant-context.js';
import { MembershipsService } from '../memberships/memberships.service.js';
import type { OrganizationMembershipEntity } from '../memberships/entities/organization-membership.entity.js';
import { OrganizationsService } from '../organizations/organizations.service.js';
import { UsersService } from '../users/users.service.js';
import type { UserEntity } from '../users/entities/user.entity.js';
import { MfaChallengeService } from '../mfa/mfa-challenge.service.js';
import type { MfaChallenge } from '../mfa/mfa-challenge.service.js';
import { MfaService } from '../mfa/mfa.service.js';
import type { FactorFailure } from '../mfa/mfa.service.js';
import { RateLimits, RateLimitService } from '../redis/rate-limit.service.js';
import { AuthService } from './auth.service.js';
import type { AuthTokensResponse, LoginRequestMeta, RequestMeta } from './auth.service.js';
import type { MfaDisableDto, MfaEnrollConfirmDto, MfaEnrollDto, MfaVerifyDto } from './dto/mfa.dto.js';
import type { JwtPayload } from './jwt/jwt-payload.interface.js';

/** Everything the enrollment endpoint hands back. Provisioning material is returned ONCE. */
export interface EnrollmentProvisioning {
  enrollmentId: string;
  otpauthUri: string;
  manualKey: string;
  expiresAt: Date;
}

/**
 * The account's CURRENT MFA configuration — deliberately the smallest thing that answers
 * "should Settings → Security show MFA as on?".
 *
 * <p>
 * Note what this is NOT derived from. The access token's `amr` claim and
 * `user_sessions.mfa_method` both describe how a PARTICULAR SESSION authenticated, in the past.
 * `mfa_method='totp'` means "this session presented a TOTP", not "this account has TOTP enabled" —
 * and the two diverge exactly when it matters most. A user who disables MFA keeps a live session
 * whose recorded assurance still says `totp`; a user who enrolls has sessions that say nothing.
 * Driving a configuration screen from either would show stale state and, worse, would invite a
 * "you already have MFA" message to someone who no longer does.
 * </p>
 *
 * <p>
 * The authority is an ACTIVE row in `user_mfa_factors`, the same source the login branch consults.
 * `users.mfa_enabled` is a denormalised display flag and is deliberately not consulted here, so
 * there is no second opinion to drift.
 * </p>
 */
export interface MfaStatus {
  enabled: boolean;
  factorType?: 'totp';
}

/**
 * Orchestrates the MFA HTTP operations: the second login leg, and authenticated self-service.
 *
 * <h3>Where the boundaries are</h3>
 * <ul>
 *   <li>{@link MfaService} owns factor lifecycle and cryptographic verification.</li>
 *   <li>{@link AuthService} owns password verification and session issuance.</li>
 *   <li>This class owns the SEQUENCE — what must be true, in what order, before either is
 *       allowed to act — plus throttling and audit.</li>
 *   <li>The controller owns HTTP and nothing else.</li>
 * </ul>
 *
 * <h3>Identity never comes from the request</h3>
 * <p>
 * For the login leg it comes from the server-side challenge; for self-service it comes from the
 * verified JWT. In neither case does a body field decide whose factor is being operated on.
 * </p>
 */
@Injectable()
export class MfaAuthService {
  constructor(
    private readonly authService: AuthService,
    private readonly mfa: MfaService,
    private readonly challenges: MfaChallengeService,
    private readonly rateLimits: RateLimitService,
    private readonly users: UsersService,
    private readonly memberships: MembershipsService,
    private readonly orgs: OrganizationsService,
    private readonly audit: AuditService,
    private readonly tenantContext: TenantContext,
  ) {}

  /**
   * ONE failure shape for every unsuccessful second-factor interaction.
   *
   * <p>
   * Wrong TOTP, wrong recovery code, expired challenge, already-consumed challenge, revoked
   * factor, removed membership, deactivated account — all of them produce exactly this. The
   * distinctions are real and they are recorded in the audit log, but exposing any of them would
   * turn the endpoint into an oracle: "expired challenge" versus "wrong code" tells an attacker
   * whether their captured token is still live, and "no factor" confirms an account's MFA state.
   * </p>
   *
   * <p>
   * Note the deliberate reuse of the login failure's code and message, so an MFA failure is not
   * even distinguishable from a password failure by an off-path observer.
   * </p>
   */
  private invalidCredentials(): UnauthorizedException {
    return new UnauthorizedException({
      code: ErrorCode.AUTH_TOKEN_INVALID,
      message: 'Invalid credentials',
    });
  }

  // ── Login: second leg ───────────────────────────────────────────────────────────────────────

  /**
   * Completes a login that passed the password leg, by verifying the second factor.
   *
   * <h3>The ordering, and why every step sits where it does</h3>
   *
   * <ol>
   *   <li><b>PEEK</b> the challenge — read without consuming. Claiming first would let a single
   *       typo destroy the challenge and send the user back to the password screen, which is the
   *       denial-of-service the five-attempt budget exists to prevent.</li>
   *   <li><b>Re-authorize</b> the subject against CURRENT state. A challenge issued two minutes
   *       ago is not evidence that the account is still active or the membership still exists.</li>
   *   <li><b>Preliminary verification</b> — cryptographic only, and it MUTATES NOTHING. A wrong
   *       code costs one attempt and no state.</li>
   *   <li><b>CLAIM</b> the challenge, atomically. This is the ownership gate, and it now sits
   *       BEFORE any permanent mutation.</li>
   *   <li><b>Authoritative commit</b>, in one transaction: re-validate the factor under lock,
   *       advance the counter or consume the recovery code, and create the session family —
   *       together, so there is no partial-commit window.</li>
   * </ol>
   *
   * <h3>Why the claim precedes the mutation</h3>
   * <p>
   * Only one concurrent request can own a challenge, but every one of them can hold a valid
   * credential. With the mutation ahead of the claim, a request that was always going to lose the
   * race would still permanently advance the TOTP counter or burn a recovery code — spending the
   * user's credentials on an authentication that never happened, and doing so invisibly. Claiming
   * first means the losers mutate nothing at all: no counter movement, no consumed code, no
   * session, no refresh state.
   * </p>
   *
   * <h3>What is deliberately NOT undone</h3>
   * <p>
   * If the authoritative transaction fails after the claim succeeded, the challenge stays
   * consumed and the user restarts from the password. The challenge is NOT restored. Recreating
   * it would turn a strictly single-use token into one whose reusability depends on how a previous
   * attempt failed — an occasional extra sign-in is much the better trade.
   * </p>
   *
   * <p>
   * Concurrency behaviour here is exercised by the focused ordering tests below and proven
   * end-to-end against real PostgreSQL in the Stage B proof suite.
   * </p>
   */
  async completeChallenge(dto: MfaVerifyDto, meta: LoginRequestMeta): Promise<AuthTokensResponse> {
    const challenge = await this.challenges.peek(dto.challengeToken);
    if (!challenge) throw this.invalidCredentials();

    const authorized = await this.reauthorizeChallengeSubject(challenge);
    if (!authorized) {
      // The challenge can never succeed now, so it is destroyed rather than left to be guessed
      // against for the rest of its TTL. No attempt is charged: the credential was never
      // examined, and this is not a credential failure.
      await this.challenges.destroy(dto.challengeToken);
      this.writeChallengeAudit(challenge, 'auth.mfa.challenge.failed', meta, 'authority_revoked');
      throw this.invalidCredentials();
    }

    // Infrastructure faults (Vault sealed, PostgreSQL down, Redis down) raise out of here rather
    // than returning a failure — which is what keeps them from consuming an attempt.
    const preliminary = await this.mfa.verifyFactorPreliminary({
      userId: challenge.userId,
      organizationId: challenge.organizationId,
      code: dto.code,
    });

    if (!preliminary.ok) {
      await this.recordFactorFailure(dto.challengeToken, challenge, preliminary.failure, meta);
      throw this.invalidCredentials();
    }

    // ── Ownership gate ────────────────────────────────────────────────────────────────────────
    // Nothing permanent has happened yet. Everything after this line is reached by at most one
    // request per challenge.
    const claim = await this.challenges.claim(dto.challengeToken);
    if (claim.outcome !== 'claimed') {
      // Another request owns this challenge. Discard the candidate: it was never spent, so the
      // user's counter has not moved and their recovery code is still usable.
      this.writeChallengeAudit(challenge, 'auth.mfa.challenge.failed', meta, 'challenge_consumed');
      throw this.invalidCredentials();
    }

    // ── Authoritative transaction ─────────────────────────────────────────────────────────────
    // The credential mutation and the session creation share ONE transaction. If either fails,
    // both roll back, and the caller is left with a consumed challenge and no partial state.
    const outcome = await this.tenantContext.runInOrganization(
      challenge.organizationId,
      async (manager) => {
        const commit = await this.mfa.commitFactorUse(
          manager,
          challenge.userId,
          preliminary.candidate,
        );
        if (!commit.ok) return { ok: false as const, failure: commit.failure };

        const tokens = await this.authService.issueAuthenticatedSession(
          authorized.user,
          authorized.membership,
          meta,
          manager,
          // The method that ACTUALLY committed, reported by MfaService — never a client claim,
          // and never re-inferred from the submitted string.
          commit.method,
        );

        // MANDATORY audit, in the SAME transaction as the credential mutation and the session.
        //
        // All three commit together or none does. If an audit INSERT fails here the rollback
        // takes the TOTP counter advancement or the consumed recovery code with it, so the
        // user's credential is NOT spent on an authentication that left no record. The challenge
        // stays claimed — that is the previously approved cross-system behaviour and is
        // deliberately unchanged.
        if (commit.method === 'recovery_code') {
          await this.auditInTransaction(manager, challenge, 'auth.mfa.recovery_code.used', meta);
        }
        await this.auditInTransaction(manager, challenge, 'auth.mfa.challenge.succeeded', meta);
        await this.audit.writeInTransaction(manager, {
          organizationId: challenge.organizationId,
          action: 'auth.login.success',
          resourceType: 'user',
          resourceId: challenge.userId,
          actorUserId: challenge.userId,
          ipAddress: meta.ipAddress,
          changes: { second_factor: commit.method },
        });

        return { ok: true as const, tokens, method: commit.method };
      },
    );

    if (!outcome.ok) {
      // Lost the authoritative race, or the factor changed under us. The challenge is already
      // spent and stays spent; nothing was mutated. No attempt is charged — the credential was
      // valid, and the challenge is gone in any case.
      this.writeChallengeAudit(challenge, 'auth.mfa.challenge.failed', meta, outcome.failure);
      throw this.invalidCredentials();
    }

    // The success audit rows were written inside the transaction above, so reaching here means
    // they are committed alongside the session.
    return outcome.tokens;
  }

  /**
   * Re-checks that the subject of a challenge may still authenticate, against CURRENT state.
   *
   * Deactivation and membership removal must take effect between the password leg and the second
   * factor, not merely at the next login. Returns null rather than throwing so the caller controls
   * the (deliberately indistinguishable) response.
   */
  private async reauthorizeChallengeSubject(
    challenge: MfaChallenge,
  ): Promise<{ user: UserEntity; membership: OrganizationMembershipEntity } | null> {
    return this.tenantContext.runInOrganization(challenge.organizationId, async (manager) => {
      const user = await this.users
        .findById(challenge.userId, challenge.organizationId, manager)
        .catch(() => null);
      if (!user || user.deactivatedAt !== null) return null;

      const membership = await this.memberships.findActive(
        user.id,
        challenge.organizationId,
        manager,
      );
      if (!membership) return null;

      return { user, membership };
    });
  }

  /**
   * Applies the consequences of a failed factor verification.
   *
   * <p>
   * The distinction this encodes is the one {@link FactorFailure} exists for: only a genuine
   * CREDENTIAL failure spends one of the five attempts. A factor that was revoked or replaced
   * mid-login is a state failure — the user did nothing wrong and the challenge is simply dead, so
   * it is destroyed outright instead of being charged.
   * </p>
   */
  private async recordFactorFailure(
    rawToken: string,
    challenge: MfaChallenge,
    failure: FactorFailure,
    meta: LoginRequestMeta,
  ): Promise<void> {
    if (failure === 'invalid_code' || failure === 'replayed_code') {
      const { exhausted } = await this.challenges.recordFailedAttempt(rawToken);
      this.writeChallengeAudit(
        challenge,
        exhausted ? 'auth.mfa.challenge.locked' : 'auth.mfa.challenge.failed',
        meta,
        failure,
      );
      return;
    }

    await this.challenges.destroy(rawToken);
    this.writeChallengeAudit(challenge, 'auth.mfa.challenge.failed', meta, failure);
  }

  /**
   * Audit for a challenge event.
   *
   * `reason` is a fixed vocabulary term, never the submitted code, the challenge token, or any
   * part of either.
   */
  /**
   * MANDATORY challenge audit inside the caller's transaction.
   *
   * The fail-closed counterpart to {@link writeChallengeAudit}: used only for SUCCESS events,
   * where the row must commit with the state change or the whole operation must roll back.
   */
  private async auditInTransaction(
    manager: EntityManager,
    challenge: MfaChallenge,
    action: 'auth.mfa.challenge.succeeded' | 'auth.mfa.recovery_code.used',
    meta: RequestMeta,
  ): Promise<void> {
    await this.audit.writeInTransaction(manager, {
      organizationId: challenge.organizationId,
      action,
      resourceType: 'user',
      resourceId: challenge.userId,
      actorUserId: challenge.userId,
      ipAddress: meta.ipAddress,
    });
  }

  /**
   * Fire-and-forget challenge audit, for FAILURE events only.
   *
   * A denial that has already happened stays denied even if its audit row cannot be written —
   * enlisting these in a transaction would let an audit outage roll a rejection back into a
   * success, which is strictly worse than a missing failure record.
   */
  private writeChallengeAudit(
    challenge: MfaChallenge,
    action:
      | 'auth.mfa.challenge.failed'
      | 'auth.mfa.challenge.locked'
      | 'auth.mfa.challenge.succeeded'
      | 'auth.mfa.recovery_code.used',
    meta: RequestMeta,
    reason?: string,
  ): void {
    this.audit.write({
      organizationId: challenge.organizationId,
      action,
      resourceType: 'user',
      resourceId: challenge.userId,
      actorUserId: challenge.userId,
      ipAddress: meta.ipAddress,
      changes: reason ? { reason } : null,
    });
  }

  // ── Self-service ────────────────────────────────────────────────────────────────────────────

  /**
   * Re-authenticates the caller's password and confirms they are still entitled to act.
   *
   * <p>
   * An access token proves who the caller is; it does NOT prove that the person at the keyboard is
   * them. Enrolling or removing a second factor changes the account's security posture, so it
   * demands fresh proof of the password — otherwise a stolen or borrowed token is enough to
   * silently swap the second factor for the attacker's own.
   * </p>
   *
   * <p>
   * The subject is the token's `sub`, looked up BY ID. Nothing in the request body selects whose
   * password is checked.
   * </p>
   */
  private async requireReauthenticatedSelf(
    actor: JwtPayload,
    currentPassword: string,
    meta: LoginRequestMeta,
  ): Promise<{ user: UserEntity & { passwordHash: string | null }; membership: OrganizationMembershipEntity }> {
    // Throttle BEFORE the password is examined, and charge every attempt regardless of outcome.
    // A valid access token must not become an unlimited password oracle: without this, an
    // attacker holding a stolen token could grind the account password against an endpoint the
    // login limiter never sees. The client-address bucket is shared with login deliberately —
    // one attacker, one address, one budget across both surfaces.
    await this.rateLimits.enforceAll([
      {
        rule: RateLimits.SECURITY_ACTION_REAUTH,
        identity: RateLimitService.userIdentity(actor.org, actor.sub),
      },
      { rule: RateLimits.PASSWORD_PER_IP, identity: meta.clientIp },
    ]);

    const result = await this.tenantContext.runInOrganization(actor.org, async (manager) => {
      const user = await this.users
        .findByIdWithCredentials(actor.sub, actor.org, manager)
        .catch(() => null);
      if (!user || user.deactivatedAt !== null || !user.passwordHash) return null;

      const membership = await this.memberships.findActive(user.id, actor.org, manager);
      if (!membership) return null;

      if (!(await argon2.verify(user.passwordHash, currentPassword))) return null;

      return { user, membership };
    });

    if (!result) {
      this.audit.write({
        organizationId: actor.org,
        action: 'auth.login.failure',
        resourceType: 'user',
        resourceId: actor.sub,
        actorUserId: actor.sub,
        ipAddress: meta.ipAddress,
        changes: { reason: 'mfa_reauthentication_failed' },
      });
      throw this.invalidCredentials();
    }

    return result;
  }

  /** Confirms the caller is still an active member, without re-checking their password. */
  private async requireActiveSelf(actor: JwtPayload): Promise<void> {
    const membership = await this.tenantContext.runInOrganization(actor.org, async (manager) => {
      const user = await this.users.findById(actor.sub, actor.org, manager).catch(() => null);
      if (!user || user.deactivatedAt !== null) return null;
      return this.memberships.findActive(actor.sub, actor.org, manager);
    });

    if (!membership) throw this.invalidCredentials();
  }

  /**
   * The caller's own current MFA configuration.
   *
   * <p>
   * Returns only what a settings screen needs to decide between "Enable" and "Disable". No factor
   * id, no ciphertext, no seed, no `last_used_counter`, no recovery-code counts, no Vault key
   * reference — none of which a UI needs, and all of which would be a disclosure to anyone who
   * gets hold of a token. Scoped to `sub` from the verified token, so it cannot be asked about
   * anyone else.
   * </p>
   */
  async status(actor: JwtPayload): Promise<MfaStatus> {
    const factor = await this.tenantContext.runInOrganization(actor.org, (manager) =>
      this.mfa.findActiveFactor(manager, actor.sub),
    );

    // Absent rather than false-and-a-type: nothing downstream can mistake a defaulted factorType
    // for a configured one.
    return factor ? { enabled: true, factorType: 'totp' } : { enabled: false };
  }

  /**
   * Starts enrollment and returns the provisioning material ONCE.
   *
   * The otpauth URI embeds the seed, so it is returned in this response and never written to a
   * log, an audit row, or anywhere it could be read a second time. If the user loses it they
   * restart enrollment, which supersedes the pending factor and generates a fresh seed.
   */
  async beginEnrollment(
    actor: JwtPayload,
    dto: MfaEnrollDto,
    meta: LoginRequestMeta,
  ): Promise<EnrollmentProvisioning> {
    const organization = await this.orgs.assertActive(actor.org);
    const { user } = await this.requireReauthenticatedSelf(actor, dto.currentPassword, meta);

    const provisioning = await this.mfa.beginEnrollment({
      userId: user.id,
      organizationId: actor.org,
      accountName: user.email,
      organizationName: organization.name,
    });

    // enrollmentId only. The URI and the manual key are the secret in another encoding.
    this.audit.write({
      organizationId: actor.org,
      action: 'auth.mfa.enroll.started',
      resourceType: 'mfa_factor',
      resourceId: provisioning.enrollmentId,
      actorUserId: user.id,
      ipAddress: meta.ipAddress,
    });

    return provisioning;
  }

  /**
   * Confirms enrollment, activating the factor and returning recovery codes ONCE.
   *
   * <p>
   * No replacement access token and no new refresh cookie are issued, even though this call
   * revokes every refresh family the user has — including the caller's own. That is deliberate:
   * enabling MFA raises the account's assurance level, and the session that made the request was
   * established with a password alone. Handing back a fresh session here would mint a
   * password-only session at the exact moment the account stopped being password-only. The user
   * signs in again and gets a session whose recorded assurance is truthful.
   * </p>
   */
  async confirmEnrollment(
    actor: JwtPayload,
    dto: MfaEnrollConfirmDto,
    meta: RequestMeta,
  ): Promise<{ recoveryCodes: string[] }> {
    await this.rateLimits.enforce(
      RateLimits.ENROLL_CONFIRM,
      RateLimitService.userIdentity(actor.org, actor.sub),
    );
    await this.requireActiveSelf(actor);

    const result = await this.mfa.confirmEnrollment({
      userId: actor.sub,
      organizationId: actor.org,
      enrollmentId: dto.enrollmentId,
      code: dto.code,
      // MANDATORY and in-transaction: enabling MFA is a security-state change, so if any of
      // these rows cannot be written the activation itself rolls back and MFA stays off.
      auditInTransaction: async (manager) => {
        for (const entry of [
          { action: 'auth.mfa.enroll.confirmed' as const, resourceType: 'mfa_factor', resourceId: dto.enrollmentId },
          { action: 'auth.mfa.recovery_codes.regenerated' as const, resourceType: 'user', resourceId: actor.sub },
          { action: 'auth.mfa.sessions_revoked' as const, resourceType: 'user', resourceId: actor.sub,
            changes: { reason: 'mfa_state_changed' } },
        ]) {
          await this.audit.writeInTransaction(manager, {
            organizationId: actor.org,
            actorUserId: actor.sub,
            ipAddress: meta.ipAddress,
            ...entry,
          });
        }
      },
    });

    if (!result.ok) {
      this.audit.write({
        organizationId: actor.org,
        action: 'auth.mfa.enroll.cancelled',
        resourceType: 'mfa_factor',
        resourceId: dto.enrollmentId,
        actorUserId: actor.sub,
        ipAddress: meta.ipAddress,
        changes: { reason: result.failure },
      });
      throw this.invalidCredentials();
    }

    // The success rows were written inside the activation transaction above.
    return { recoveryCodes: result.recoveryCodes };
  }

  /**
   * Self-service disable: password AND a working second factor.
   *
   * <p>
   * Requiring the second factor is the point. If the password alone could remove MFA, then MFA
   * would protect nothing that the password does not already protect — an attacker holding the
   * password would simply turn it off and log in. There is deliberately no administrator override
   * and no reset path in this batch; a user who has lost both their authenticator and their
   * recovery codes is locked out, and recovering that is an operator decision that has not been
   * designed yet.
   * </p>
   */
  async disable(actor: JwtPayload, dto: MfaDisableDto, meta: LoginRequestMeta): Promise<void> {
    const identity = RateLimitService.userIdentity(actor.org, actor.sub);

    // The second-factor budget, checked before anything is examined. Disable has no login
    // challenge behind it, so it does not inherit the challenge's five-attempt allowance — and
    // without an equivalent bound a six-digit code is open to unlimited guessing by anyone who
    // holds a token and the password. Read-only here; only a genuine credential failure charges
    // it, below.
    await this.rateLimits.check(RateLimits.DISABLE_FACTOR, identity);

    // Password re-authentication is throttled separately, inside this call.
    const { user } = await this.requireReauthenticatedSelf(actor, dto.currentPassword, meta);

    // Both phases together: there is no challenge to race for here, so no losing request whose
    // mutation would be wasted, and nothing is gained by splitting them.
    const verification = await this.mfa.verifyFactor({
      userId: user.id,
      organizationId: actor.org,
      code: dto.code,
    });

    if (!verification.ok) {
      // A CREDENTIAL failure, and only that, spends one of the five. Infrastructure faults raise
      // out of verifyFactor before reaching this line, so an outage can never lock an account
      // out — nor can an attacker who is able to degrade Vault or PostgreSQL.
      await this.rateLimits.penalize(RateLimits.DISABLE_FACTOR, identity);

      this.audit.write({
        organizationId: actor.org,
        action: 'auth.mfa.challenge.failed',
        resourceType: 'user',
        resourceId: user.id,
        actorUserId: user.id,
        ipAddress: meta.ipAddress,
        changes: { reason: verification.failure, context: 'disable' },
      });
      throw this.invalidCredentials();
    }

    // Reached only after both factors verified, so this cannot be used to erase failed attempts.
    await this.rateLimits.reset(RateLimits.DISABLE_FACTOR, identity);

    if (verification.method === 'recovery_code') {
      this.audit.write({
        organizationId: actor.org,
        action: 'auth.mfa.recovery_code.used',
        resourceType: 'user',
        resourceId: user.id,
        actorUserId: user.id,
        ipAddress: meta.ipAddress,
        changes: { context: 'disable' },
      });
    }

    await this.mfa.disable({
      userId: user.id,
      organizationId: actor.org,
      // Fail-closed: if these rows cannot be written, MFA is NOT disabled.
      auditInTransaction: async (manager) => {
        for (const entry of [
          { action: 'auth.mfa.disabled' as const, changes: null },
          { action: 'auth.mfa.sessions_revoked' as const, changes: { reason: 'mfa_state_changed' } },
        ]) {
          await this.audit.writeInTransaction(manager, {
            organizationId: actor.org,
            resourceType: 'user',
            resourceId: user.id,
            actorUserId: user.id,
            ipAddress: meta.ipAddress,
            ...entry,
          });
        }
      },
    });
  }
}

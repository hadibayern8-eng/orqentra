import { HttpException, HttpStatus, Inject, Injectable, Logger, ServiceUnavailableException } from '@nestjs/common';
import { createHash } from 'crypto';
import type { Request } from 'express';
import Redis from 'ioredis';
import { ErrorCode } from '@orqentra/shared-types';
import { REDIS_CLIENT } from './redis.constants.js';

export interface RateLimitRule {
  /** Stable name, used only to namespace the counter. */
  bucket: string;
  limit: number;
  windowSeconds: number;
}

/**
 * The approved authentication limits. MFA is not safe to ship without these: a six-digit code is
 * one in a million, which is only meaningful if guesses are bounded.
 */
export const RateLimits = {
  /** Password attempts for one account. */
  PASSWORD_PER_ACCOUNT: { bucket: 'login:acct', limit: 10, windowSeconds: 900 } as RateLimitRule,
  /** Password attempts from one client address — catches spraying across many accounts. */
  PASSWORD_PER_IP: { bucket: 'login:ip', limit: 50, windowSeconds: 900 } as RateLimitRule,
  /** How often an account may reach the second-factor stage at all. */
  CHALLENGE_CREATE: { bucket: 'mfa:challenge', limit: 10, windowSeconds: 900 } as RateLimitRule,
  /** Enrollment confirmations, which also submit TOTP codes. */
  ENROLL_CONFIRM: { bucket: 'mfa:enroll', limit: 10, windowSeconds: 900 } as RateLimitRule,

  /**
   * Password RE-authentication by an already authenticated caller.
   *
   * Enroll and disable both take the account password on top of a valid access token. Without
   * this, a stolen or borrowed token is an unlimited password oracle: an attacker could grind the
   * password at their leisure against an endpoint that the login limiter never sees. Every
   * attempt is charged whether the password was right or wrong, so the counter cannot be reset by
   * interleaving correct guesses.
   */
  SECURITY_ACTION_REAUTH: { bucket: 'sec:reauth', limit: 10, windowSeconds: 900 } as RateLimitRule,

  /**
   * FAILED second-factor attempts on disable.
   *
   * Disable accepts a TOTP or recovery code but has no login challenge behind it, so it does not
   * inherit the challenge's five-attempt budget — leaving a six-digit code exposed to unbounded
   * guessing by anyone holding a token and the password. This restores an equivalent bound.
   *
   * Counted on FAILURE only and cleared on success, which is why it is enforced through
   * {@link RateLimitService.check} / {@link RateLimitService.penalize} rather than `consume`:
   * a legitimate user retyping a code that expired mid-submission should not be pushed towards a
   * lockout by their own successful attempts.
   */
  DISABLE_FACTOR: { bucket: 'sec:disable-factor', limit: 5, windowSeconds: 900 } as RateLimitRule,

  /**
   * FAILED service-principal authentications, per principal PER SOURCE ADDRESS.
   *
   * <p>
   * WHY THE ADDRESS IS IN THE KEY, AND WHY THIS IS FAILURE-ONLY. There is exactly ONE service
   * principal, so a bucket keyed on the client id alone would be a GLOBAL bucket: anyone able to
   * reach this endpoint could spray wrong secrets and lock out the real caller for every tenant at
   * once. Including the socket address confines an attacker to their own address. Counting only
   * FAILURES means legitimate, successful minting never accumulates lockout state — the same
   * reasoning DISABLE_FACTOR already applies, enforced through check/penalize rather than consume.
   * </p>
   */
  SERVICE_TOKEN_FAILURE: {
    bucket: 'svc:token-fail',
    limit: 10,
    windowSeconds: 900,
  } as RateLimitRule,

  /**
   * SUCCESSFUL service-token issuance, per principal PER ORGANIZATION.
   *
   * <p>
   * THE ORGANIZATION IS IN THE KEY SPECIFICALLY SO TENANTS CANNOT THROTTLE EACH OTHER. A single
   * client-id-only ceiling would let one organization's runaway minting return 429 to every other
   * organization — the same cross-tenant denial loginAccountIdentity exists to avoid, where
   * keying on the company would let one attacker lock out a whole company.
   * </p>
   *
   * <p>
   * There is deliberately NO global hard ceiling. Aggregate volume is an observability concern; as
   * an enforced limit it would reintroduce exactly the cross-tenant denial this key prevents.
   * </p>
   *
   * <p>
   * Charged only AFTER the credential verifies, so an unauthenticated caller can never consume a
   * legitimate tenant's allowance. The limit is generous because a caller is expected to cache a
   * token for most of its lifetime: steady state is roughly one request per organization per TTL.
   * </p>
   */
  SERVICE_TOKEN_ISSUE: {
    bucket: 'svc:token-issue',
    limit: 60,
    windowSeconds: 900,
  } as RateLimitRule,
} as const;

/**
 * Fixed-window counters in Redis.
 *
 * <h3>Fail closed</h3>
 * <p>
 * If Redis is unavailable this raises 503 rather than allowing the request through unlimited.
 * "Continue without rate limiting" would mean an attacker who can degrade Redis also removes the
 * brute-force protection, which converts an availability problem into an authentication one.
 * </p>
 *
 * <h3>Client identity</h3>
 * <p>
 * The IP bucket keys on the ACTUAL socket address, never on a client-supplied header — see
 * {@link clientIp}. An attacker able to set their own rate-limit identity has no rate limit.
 * </p>
 */
@Injectable()
export class RateLimitService {
  private readonly logger = new Logger(RateLimitService.name);

  constructor(@Inject(REDIS_CLIENT) private readonly redis: Redis) {}

  /**
   * Derives the rate-limit client identity.
   *
   * <p>
   * Deliberately ignores X-Forwarded-For and every other client-settable header. Express only
   * populates `req.ip` from those headers when `trust proxy` is configured, and this service is
   * not behind a trusted proxy today — so honouring them would let any caller pick their own
   * bucket, and with it an unlimited one, simply by varying a header.
   * </p>
   *
   * <p>
   * When Kong or another trusted reverse proxy is introduced, the correct change is to configure
   * Express's `trust proxy` for that specific hop and read `req.ip`. That is a deliberate
   * configuration act, which is exactly the property wanted: forwarded headers become
   * trustworthy only when someone decides they are.
   * </p>
   */
  static clientIp(req: Request): string {
    return RateLimitService.normalizeIp(req.socket?.remoteAddress ?? 'unknown');
  }

  /**
   * Collapses trivially equivalent spellings of the same address so they share one bucket.
   *
   * A dual-stack listener reports IPv4 clients as IPv6-mapped (`::ffff:127.0.0.1`), and a
   * connection over plain IPv4 reports `127.0.0.1`. Left alone, those are two buckets for one
   * client — which halves the effective limit for anyone who can reach the service both ways.
   * Casing is normalised for the same reason.
   */
  static normalizeIp(raw: string): string {
    const value = raw.trim().toLowerCase();
    const mapped = /^::ffff:(\d{1,3}(?:\.\d{1,3}){3})$/.exec(value);
    if (mapped) return mapped[1];
    if (value === '::1') return '127.0.0.1';
    return value;
  }

  /**
   * Turns an identity into a non-reversible key component.
   *
   * <p>
   * Rate-limit keys would otherwise embed email addresses, putting user PII in plaintext in
   * Redis — visible to anyone who can list keys, and retained in any Redis persistence or
   * backup. Hashing keeps the counter perfectly functional while making the key itself
   * uninformative.
   * </p>
   *
   * <p>
   * Unkeyed SHA-256 is deliberate and sufficient HERE, because this digest is index material
   * only: it is never compared against a submitted value and never authenticates anything. It is
   * not a password verifier and must never be used as one.
   * </p>
   */
  private static digest(value: string): string {
    return createHash('sha256').update(value, 'utf8').digest('hex');
  }

  /**
   * Atomically increments a counter and reports whether the caller is over the limit.
   *
   * INCR then conditional EXPIRE inside one script: a separate EXPIRE could be lost between the
   * two commands, leaving a counter with no TTL that blocks the account permanently.
   */
  async consume(rule: RateLimitRule, identity: string): Promise<{ allowed: boolean; count: number }> {
    // Identity is hashed on the way into the key, so no email or other user-controlled PII is
    // ever written to Redis as a key name.
    const key = RateLimitService.key(rule, identity);
    const script = `
      local count = redis.call('INCR', KEYS[1])
      if count == 1 then
        redis.call('EXPIRE', KEYS[1], ARGV[1])
      end
      return count
    `;

    let count: number;
    try {
      count = (await this.redis.eval(script, 1, key, String(rule.windowSeconds))) as number;
    } catch (err) {
      this.logger.error(`Redis unavailable during rate-limit check: ${(err as Error).name}`);
      throw new ServiceUnavailableException({
        code: ErrorCode.INTERNAL_ERROR,
        message: 'Authentication is temporarily unavailable',
      });
    }

    return { allowed: count <= rule.limit, count };
  }

  /**
   * Consumes and throws 429 when exhausted.
   *
   * The response deliberately carries no detail about which bucket tripped or how many attempts
   * remain: for an unauthenticated caller that would confirm an account exists.
   */
  async enforce(rule: RateLimitRule, identity: string): Promise<void> {
    const { allowed } = await this.consume(rule, identity);
    if (!allowed) throw RateLimitService.exhausted();
  }

  /**
   * Consumes SEVERAL buckets and throws once, after all of them have been charged.
   *
   * <p>
   * The "after all of them" part is the reason this exists rather than two {@link enforce} calls.
   * Enforcing in sequence means the first bucket to trip short-circuits the rest, so an attacker
   * who deliberately exhausts the cheap per-account bucket for one victim would stop incrementing
   * the per-IP bucket entirely — and could then spray other accounts from that address without
   * ever charging the IP limit. Charging every bucket on every attempt removes that.
   * </p>
   *
   * <p>
   * Sequential rather than concurrent, so the charge order is deterministic and a Redis failure
   * on the first bucket leaves no in-flight second command whose outcome nobody observes.
   * </p>
   */
  async enforceAll(checks: ReadonlyArray<{ rule: RateLimitRule; identity: string }>): Promise<void> {
    let exceeded = false;
    for (const check of checks) {
      const { allowed } = await this.consume(check.rule, check.identity);
      if (!allowed) exceeded = true;
    }
    if (exceeded) throw RateLimitService.exhausted();
  }

  /**
   * Reads a FAILURE counter and throws if it is already spent — WITHOUT incrementing it.
   *
   * <p>
   * The counterpart to {@link penalize}, for budgets that count only failures. Reading and
   * charging have to be separate operations here because at check time the request has not yet
   * been judged: charging up front would penalise the successes too, and a user whose valid code
   * expired mid-submission would walk themselves into a lockout.
   * </p>
   *
   * <p>
   * Redis remains a hard dependency — an unavailable Redis raises rather than admitting the
   * request, exactly as {@link consume} does. A failure-counted budget that fails OPEN would be
   * strictly worse than none, since it would look like protection.
   * </p>
   */
  async check(rule: RateLimitRule, identity: string): Promise<void> {
    let raw: string | null;
    try {
      raw = await this.redis.get(RateLimitService.key(rule, identity));
    } catch (err) {
      this.logger.error(`Redis unavailable during rate-limit check: ${(err as Error).name}`);
      throw new ServiceUnavailableException({
        code: ErrorCode.INTERNAL_ERROR,
        message: 'Authentication is temporarily unavailable',
      });
    }

    if (raw !== null && Number.parseInt(raw, 10) >= rule.limit) throw RateLimitService.exhausted();
  }

  /**
   * Charges one FAILURE against a budget.
   *
   * Call this ONLY for a genuine credential failure. An infrastructure fault — Vault sealed,
   * PostgreSQL unreachable — must never consume a user's allowance, or an outage becomes a
   * lockout, and an attacker who can degrade a dependency can lock out any account they name.
   */
  async penalize(rule: RateLimitRule, identity: string): Promise<void> {
    await this.consume(rule, identity);
  }

  /**
   * Clears a FAILURE budget after a successful, fully authenticated action.
   *
   * Safe because it is only ever reached once the credential has actually been verified — it
   * cannot be triggered by an attacker to erase their own failed attempts.
   */
  async reset(rule: RateLimitRule, identity: string): Promise<void> {
    try {
      await this.redis.del(RateLimitService.key(rule, identity));
    } catch (err) {
      // A budget that fails to clear is a usability problem, not a security one: the window
      // expires on its own. Never let it break an action that has already succeeded.
      this.logger.warn(`Redis unavailable while clearing a rate-limit budget: ${(err as Error).name}`);
    }
  }

  /** The Redis key for a rule and identity. Identity is hashed; see {@link digest}. */
  private static key(rule: RateLimitRule, identity: string): string {
    return `ratelimit:${rule.bucket}:${RateLimitService.digest(identity)}`;
  }

  /** One shape for every throttled response, so no bucket is identifiable from the outside. */
  private static exhausted(): HttpException {
    return new HttpException(
      { code: ErrorCode.QUOTA_API_RATE_LIMIT, message: 'Too many attempts. Try again later.' },
      HttpStatus.TOO_MANY_REQUESTS,
    );
  }

  /**
   * Canonical account identity for throttling.
   *
   * Normalised so that casing or surrounding whitespace cannot be used to obtain a fresh budget.
   * The value is hashed before it becomes a Redis key — see {@link digest}.
   *
   * Applied on NORMALISED INPUT before the account is known to exist, so an unknown user, a wrong
   * password and a real account all consume the same bucket. Throttling only after proving
   * existence would itself be an account-existence oracle.
   */
  static accountIdentity(organizationId: string, email: string): string {
    return `${organizationId.trim().toLowerCase()}|${email.trim().toLowerCase()}`;
  }

  /**
   * Account identity for the LOGIN path specifically: the email alone.
   *
   * WHY LOGIN CANNOT KEY ON THE ORGANIZATION ANY MORE. Login now takes a company NAME, which the
   * caller composes freely. If the tenant were part of the key, an attacker could submit a
   * different company string on every attempt and receive a fresh budget each time for the same
   * account — the bucket would be trivially evaded by varying a field that has no bearing on which
   * account is being attacked.
   *
   * Keying on email alone is sound here because users.email is UNIQUE across the whole database,
   * so one email is exactly one account regardless of tenant. It is also why the bucket must not be
   * keyed on the company: throttling by tenant would let one attacker lock every user of a company
   * out of their own product.
   *
   * Kept separate from {@link accountIdentity} rather than changing it, so any caller with
   * different semantics keeps the identity it was written against.
   */
  static loginAccountIdentity(email: string): string {
    return `login|${email.trim().toLowerCase()}`;
  }

  /**
   * Canonical identity for throttling an ALREADY AUTHENTICATED caller.
   *
   * Keyed on the user id from the verified token rather than on anything in the request body, so
   * a caller cannot obtain a fresh budget by varying what they submit. Hashed into the key like
   * every other identity.
   */
  static userIdentity(organizationId: string, userId: string): string {
    return `${organizationId.trim().toLowerCase()}|${userId.trim().toLowerCase()}`;
  }

  /**
   * FAILURE identity for a service principal: the principal AND the source address.
   *
   * The address comes from {@link clientIp} — the socket, never a forwarded header — so a caller
   * cannot obtain a fresh budget by varying what they send. Both components are required: without
   * the address this bucket would be global, and a single attacker could deny every tenant at once
   * by exhausting the only service principal's allowance.
   */
  static servicePrincipalFailureIdentity(clientId: string, clientIp: string): string {
    return `svcfail|${clientId.trim()}|${clientIp.trim().toLowerCase()}`;
  }

  /**
   * ISSUANCE identity for a service principal: the principal AND the organization.
   *
   * The organization is what makes this bucket tenant-isolating. It is taken from the validated
   * request after the credential has been verified, so it is not an unauthenticated caller's
   * choice of whose budget to spend.
   *
   * clientId is NOT lowercased: it is an opaque configured identifier, and case-folding it would
   * merge two principals that a future deployment deliberately spelled differently.
   */
  static servicePrincipalIssueIdentity(clientId: string, organizationId: string): string {
    return `svcissue|${clientId.trim()}|${organizationId.trim().toLowerCase()}`;
  }
}

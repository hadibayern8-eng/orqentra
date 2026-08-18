import { Inject, Injectable, Logger, ServiceUnavailableException } from '@nestjs/common';
import { ConfigService } from '@nestjs/config';
import { createHash, randomBytes } from 'crypto';
import Redis from 'ioredis';
import { ErrorCode } from '@orqentra/shared-types';
import { REDIS_CLIENT } from '../redis/redis.constants.js';

/** Server-side state for a login that has passed the password leg but not the second factor. */
export interface MfaChallenge {
  userId: string;
  organizationId: string;
  attempts: number;
}

export type ChallengeClaim =
  | { outcome: 'claimed'; challenge: MfaChallenge }
  | { outcome: 'not_found' }
  | { outcome: 'attempts_exhausted' };

/**
 * The MFA login challenge: proof that the password leg succeeded, held server-side.
 *
 * <h3>Why an opaque token and not a JWT</h3>
 * <p>
 * A signed "password verified" object would be a bearer assertion the client holds and can
 * replay until expiry. This is a pointer to server state instead, so it can be consumed exactly
 * once and destroyed on abuse — neither of which a stateless token allows.
 * </p>
 *
 * <h3>Why the key is a digest</h3>
 * <p>
 * The raw token goes to the client; Redis is keyed by SHA-256 of it. Anyone who can enumerate
 * Redis keys therefore learns nothing usable — the keys are not bearer credentials. It is the
 * same reasoning as storing password verifiers rather than passwords, applied to a short-lived
 * secret. SHA-256 without a work factor is appropriate here precisely because the token is
 * 256 bits of CSPRNG output: there is no dictionary to attack.
 * </p>
 *
 * <h3>Fail closed</h3>
 * <p>
 * Redis is a security dependency, not a cache. If it is unavailable this service raises rather
 * than letting authentication proceed unchallenged — a degraded path that skipped the second
 * factor would be an authentication bypass triggered by an outage.
 * </p>
 */
@Injectable()
export class MfaChallengeService {
  private readonly logger = new Logger(MfaChallengeService.name);

  constructor(
    @Inject(REDIS_CLIENT) private readonly redis: Redis,
    private readonly config: ConfigService,
  ) {}

  private get ttlSeconds(): number {
    return this.config.get<number>('MFA_CHALLENGE_TTL_SECONDS', 300);
  }

  private get maxAttempts(): number {
    return this.config.get<number>('MFA_MAX_ATTEMPTS', 5);
  }

  /** Redis key for a raw token. The raw value itself is never used as a key. */
  private key(rawToken: string): string {
    const digest = createHash('sha256').update(rawToken, 'utf8').digest('hex');
    return `mfa:challenge:${digest}`;
  }

  private unavailable(operation: string, err: unknown): never {
    // Message and operation only — never the key, the token, or the stored state.
    this.logger.error(`Redis unavailable during ${operation}: ${(err as Error).name}`);
    throw new ServiceUnavailableException({
      code: ErrorCode.INTERNAL_ERROR,
      message: 'Authentication is temporarily unavailable',
    });
  }

  /**
   * Creates a challenge and returns the RAW token, which is the only copy the client ever sees.
   *
   * 256 bits of CSPRNG: not guessable, and not enumerable within the 5-minute window.
   */
  async create(userId: string, organizationId: string): Promise<{ rawToken: string; expiresIn: number }> {
    const rawToken = randomBytes(32).toString('base64url');
    const state: MfaChallenge = { userId, organizationId, attempts: 0 };

    try {
      // NX so a (cryptographically impossible) collision cannot overwrite a live challenge.
      await this.redis.set(this.key(rawToken), JSON.stringify(state), 'EX', this.ttlSeconds, 'NX');
    } catch (err) {
      this.unavailable('challenge create', err);
    }

    return { rawToken, expiresIn: this.ttlSeconds };
  }

  /**
   * Atomically claims a challenge: reads it, deletes it, and returns its state — or reports that
   * it was not there.
   *
   * <p>
   * This is the single-use guarantee, and it is why the implementation is a Lua script rather
   * than GET followed by DEL. Redis executes a script atomically, so of two concurrent verifies
   * presenting the same challenge exactly one observes the key and deletes it; the other sees
   * nothing. A GET/DEL pair would let both read the same live state and both proceed to create a
   * session, which is precisely the outcome the challenge exists to prevent.
   * </p>
   *
   * <p>
   * Claiming happens only AFTER the factor has been verified. Claiming first would let a wrong
   * code destroy the challenge, turning a typo into a forced re-login.
   * </p>
   */
  async claim(rawToken: string): Promise<ChallengeClaim> {
    const script = `
      local value = redis.call('GET', KEYS[1])
      if not value then return nil end
      redis.call('DEL', KEYS[1])
      return value
    `;

    let raw: string | null;
    try {
      raw = (await this.redis.eval(script, 1, this.key(rawToken))) as string | null;
    } catch (err) {
      this.unavailable('challenge claim', err);
    }

    if (!raw) return { outcome: 'not_found' };
    return { outcome: 'claimed', challenge: JSON.parse(raw) as MfaChallenge };
  }

  /**
   * Reads a challenge without consuming it, so the factor can be checked before the single-use
   * claim is spent.
   */
  async peek(rawToken: string): Promise<MfaChallenge | null> {
    try {
      const raw = await this.redis.get(this.key(rawToken));
      return raw ? (JSON.parse(raw) as MfaChallenge) : null;
    } catch (err) {
      this.unavailable('challenge read', err);
    }
  }

  /**
   * Records a FAILED factor attempt and destroys the challenge once the cap is reached.
   *
   * <p>
   * Atomic, because the attempt budget is the only thing standing between a six-digit code and
   * brute force: a read-modify-write would let concurrent guesses share a single increment. The
   * script also preserves the key's remaining TTL rather than extending it, so failed attempts
   * cannot keep a challenge alive indefinitely.
   * </p>
   *
   * <p>
   * Call this ONLY for genuine credential failures. Infrastructure faults — Vault sealed,
   * PostgreSQL down — must not consume a user's attempt budget; see MfaService.
   * </p>
   */
  async recordFailedAttempt(rawToken: string): Promise<{ exhausted: boolean; attempts: number }> {
    const script = `
      local value = redis.call('GET', KEYS[1])
      if not value then return {1, -1} end
      local ttl = redis.call('TTL', KEYS[1])
      local state = cjson.decode(value)
      state['attempts'] = state['attempts'] + 1
      if state['attempts'] >= tonumber(ARGV[1]) then
        redis.call('DEL', KEYS[1])
        return {1, state['attempts']}
      end
      if ttl > 0 then
        redis.call('SET', KEYS[1], cjson.encode(state), 'EX', ttl)
      else
        redis.call('SET', KEYS[1], cjson.encode(state))
      end
      return {0, state['attempts']}
    `;

    try {
      const [exhausted, attempts] = (await this.redis.eval(
        script,
        1,
        this.key(rawToken),
        String(this.maxAttempts),
      )) as [number, number];
      return { exhausted: exhausted === 1, attempts };
    } catch (err) {
      this.unavailable('challenge attempt', err);
    }
  }

  /** Destroys a challenge outright. Used when the factor state makes it unusable. */
  async destroy(rawToken: string): Promise<void> {
    try {
      await this.redis.del(this.key(rawToken));
    } catch (err) {
      this.unavailable('challenge destroy', err);
    }
  }
}

import { Injectable, Logger, ServiceUnavailableException } from '@nestjs/common';
import { ConfigService } from '@nestjs/config';
import { ErrorCode } from '@orqentra/shared-types';

/**
 * Encrypts and decrypts TOTP seeds with Vault Transit.
 *
 * <p>
 * The encryption key never leaves Vault: this service sends plaintext to be encrypted and
 * ciphertext to be decrypted, and PostgreSQL stores only the resulting {@code vault:v1:...}
 * string. A database dump therefore yields no usable second factors, which a locally-held key
 * could not promise — and which is why the local-AES pattern retired in Phase C/D was not
 * reintroduced here.
 * </p>
 *
 * <p>
 * IAM's Vault identity is deliberately its own: a token scoped to
 * {@code transit/encrypt/orqentra-mfa} and {@code transit/decrypt/orqentra-mfa} and nothing else.
 * It is NOT the API's connector-secret token, cannot read connector KV, cannot manage keys, and
 * cannot reach any administrative path.
 * </p>
 *
 * <h3>Fail closed</h3>
 * <p>
 * Every failure — Vault sealed, unreachable, token expired, permission denied, malformed
 * ciphertext — raises. It is never interpreted as "MFA is disabled" and never allows a token to
 * be issued. An outage that silently downgraded accounts to password-only would turn a
 * dependency failure into an authentication bypass, which is strictly worse than being unable to
 * log in.
 * </p>
 */
@Injectable()
export class MfaSecretService {
  private readonly logger = new Logger(MfaSecretService.name);

  constructor(private readonly config: ConfigService) {}

  /** The Transit key name, recorded per factor so the key can be rotated later. */
  get keyRef(): string {
    return this.config.get<string>('VAULT_MFA_KEY_NAME', 'orqentra-mfa');
  }

  private get address(): string {
    return this.config.getOrThrow<string>('VAULT_ADDR').replace(/\/+$/, '');
  }

  private get token(): string {
    const token = this.config.get<string>('ORQENTRA_VAULT_IAM_TOKEN');
    if (!token) {
      // Startup validation should have caught this; treating it as unavailable rather than
      // throwing something generic keeps the fail-closed contract uniform.
      throw new ServiceUnavailableException({
        code: ErrorCode.INTERNAL_ERROR,
        message: 'MFA is temporarily unavailable',
      });
    }
    return token;
  }

  /**
   * One Transit call.
   *
   * The response body is never logged: for `decrypt` it contains the base64 seed. Errors are
   * logged by STATUS ONLY for the same reason — Vault's error bodies can echo request context.
   */
  private async transit(operation: 'encrypt' | 'decrypt', body: Record<string, string>): Promise<Record<string, string>> {
    const url = `${this.address}/v1/transit/${operation}/${this.keyRef}`;

    let response: Response;
    try {
      response = await fetch(url, {
        method: 'POST',
        headers: { 'X-Vault-Token': this.token, 'Content-Type': 'application/json' },
        body: JSON.stringify(body),
        signal: AbortSignal.timeout(5_000),
      });
    } catch (err) {
      // Unreachable, DNS failure, TLS failure, timeout. Message only — never the request body.
      this.logger.error(`Vault transit ${operation} failed to complete: ${(err as Error).name}`);
      throw new ServiceUnavailableException({
        code: ErrorCode.INTERNAL_ERROR,
        message: 'MFA is temporarily unavailable',
      });
    }

    if (!response.ok) {
      // 403 = policy problem or expired token; 503 = sealed. Both are operational faults that
      // must NOT be reported to the caller in detail, and must never be treated as success.
      this.logger.error(`Vault transit ${operation} returned HTTP ${response.status}`);
      throw new ServiceUnavailableException({
        code: ErrorCode.INTERNAL_ERROR,
        message: 'MFA is temporarily unavailable',
      });
    }

    const json = (await response.json()) as { data?: Record<string, string> };
    if (!json.data) {
      this.logger.error(`Vault transit ${operation} returned no data block`);
      throw new ServiceUnavailableException({
        code: ErrorCode.INTERNAL_ERROR,
        message: 'MFA is temporarily unavailable',
      });
    }
    return json.data;
  }

  /**
   * Encrypts a freshly generated seed. The plaintext exists only in the caller's stack frame and
   * in this request body; it is never written to a log, a file, or the database.
   */
  async encryptSeed(seed: Buffer): Promise<{ ciphertext: string; keyRef: string }> {
    const data = await this.transit('encrypt', { plaintext: seed.toString('base64') });
    const ciphertext = data['ciphertext'];

    if (!ciphertext?.startsWith('vault:')) {
      this.logger.error('Vault transit encrypt returned an unrecognised ciphertext format');
      throw new ServiceUnavailableException({
        code: ErrorCode.INTERNAL_ERROR,
        message: 'MFA is temporarily unavailable',
      });
    }
    return { ciphertext, keyRef: this.keyRef };
  }

  /**
   * Decrypts a stored seed for verification.
   *
   * The returned Buffer is used immediately to compute candidate codes and then discarded. It is
   * never returned to a caller, serialized, cached, or logged.
   */
  async decryptSeed(ciphertext: string): Promise<Buffer> {
    const data = await this.transit('decrypt', { ciphertext });
    const plaintext = data['plaintext'];

    if (!plaintext) {
      this.logger.error('Vault transit decrypt returned no plaintext');
      throw new ServiceUnavailableException({
        code: ErrorCode.INTERNAL_ERROR,
        message: 'MFA is temporarily unavailable',
      });
    }
    return Buffer.from(plaintext, 'base64');
  }
}

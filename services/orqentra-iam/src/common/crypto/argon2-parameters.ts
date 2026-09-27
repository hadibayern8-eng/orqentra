import * as argon2 from 'argon2';

/**
 * The ONE Argon2id parameter set this service hashes and verifies with.
 *
 * <p>
 * 64 MiB memory, 3 iterations, 1 thread — tuned for server-side auth latency (~300 ms on a 2-core
 * VM). These values are byte-identical to the ones that previously lived as a module-private
 * constant in auth.service.ts, and they must stay that way: every stored password verifier and
 * every stored refresh-token verifier was produced with them.
 * </p>
 *
 * <h3>Why this is a shared primitive and not a copy</h3>
 * <p>
 * A second credential kind now needs Argon2id — the service-principal client secret. Copying the
 * options would create two parameter sets that can silently drift, and a drift in memoryCost or
 * timeCost is a security change that no type checker and no ordinary test would notice. One
 * definition, imported by every caller, makes drift impossible rather than merely unlikely.
 * </p>
 *
 * <h3>What deliberately did NOT move here</h3>
 * <p>
 * PASSWORD-DOMAIN SEMANTICS STAY IN THEIR OWN SERVICES. The minimum-password-length policy, the
 * login rate-limit buckets, the human error vocabulary and the "burn a verification on paths that
 * have no hash" helper are all properties of authenticating a PERSON. A machine credential shares
 * the algorithm and nothing else, and folding those rules into a cryptographic primitive would
 * quietly apply password policy to a CSPRNG secret.
 * </p>
 *
 * <p>
 * Hashing a non-password secret with these parameters is already established here: the refresh
 * token's secret half is CSPRNG material stored only as an Argon2id verifier, produced with this
 * exact option set.
 * </p>
 */
export const ARGON2_OPTIONS: argon2.Options & { raw?: false } = {
  type: argon2.argon2id,
  memoryCost: 65536,
  timeCost: 3,
  parallelism: 1,
};

/**
 * The shape of an Argon2id ENCODED hash, as produced by {@link hashSecret}.
 *
 * <p>
 * Used to reject configuration that supplies something other than a verifier in a hash field —
 * most importantly a plaintext secret, which would otherwise be stored in configuration and could
 * never verify anything. The check is on SHAPE only; it proves nothing about the parameters the
 * hash was produced with, and it is not a substitute for verification.
 * </p>
 */
export const ARGON2ID_ENCODED_HASH =
  /^\$argon2id\$v=\d+\$m=\d+,t=\d+,p=\d+\$[A-Za-z0-9+/]+\$[A-Za-z0-9+/]+$/;

/** True when the value has the textual shape of an Argon2id encoded hash. */
export function isArgon2idEncodedHash(value: unknown): value is string {
  return typeof value === 'string' && ARGON2ID_ENCODED_HASH.test(value);
}

/** Hashes a secret with the shared parameters. Never log the result. */
export function hashSecret(plain: string): Promise<string> {
  return argon2.hash(plain, ARGON2_OPTIONS);
}

/**
 * Verifies a secret against an encoded hash.
 *
 * <p>
 * argon2.verify is the constant-time comparison path; nothing here may be replaced with a string
 * equality test. A malformed stored hash raises rather than returning false, so a caller that
 * wants a uniform failure must catch it deliberately.
 * </p>
 */
export function verifySecret(encodedHash: string, plain: string): Promise<boolean> {
  return argon2.verify(encodedHash, plain);
}

import { createHmac, randomBytes, timingSafeEqual } from 'crypto';

/**
 * RFC 4226 (HOTP) and RFC 6238 (TOTP), implemented directly on node:crypto.
 *
 * <p>
 * Deliberately not a dependency. The algorithm is short, fully specified, and — crucially — comes
 * with published test vectors, so this file's correctness is demonstrated rather than trusted:
 * see totp.spec.ts, which asserts the exact RFC 6238 Appendix B table. A third-party package
 * would add supply-chain surface to the single most security-critical calculation in the service
 * without making it any more verifiable.
 * </p>
 *
 * <p>
 * The profile is fixed at 6 digits / 30-second step / SHA-1. SHA-1 here is not a security
 * weakness — HMAC-SHA1 is unbroken, and RFC 6238 defines it as the default — but it IS a
 * compatibility requirement: Microsoft Authenticator's "Other account" flow and several
 * hardware tokens assume it, and silently emitting SHA-256 produces codes that simply never
 * match with no diagnosable error.
 * </p>
 */

export const TOTP_DIGITS = 6;
export const TOTP_STEP_SECONDS = 30;
export const TOTP_ALGORITHM = 'sha1';

/** How many steps either side of the current one are accepted. ±1 ≈ ±30s of clock drift. */
export const TOTP_WINDOW_STEPS = 1;

const BASE32_ALPHABET = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';

/**
 * Encodes bytes as unpadded RFC 4648 base32.
 *
 * Authenticator apps expect base32 for the manual-entry key, and padding is conventionally
 * omitted in otpauth:// URIs — Microsoft Authenticator rejects some padded variants.
 */
export function base32Encode(buffer: Buffer): string {
  let bits = 0;
  let value = 0;
  let output = '';

  for (const byte of buffer) {
    value = (value << 8) | byte;
    bits += 8;
    while (bits >= 5) {
      output += BASE32_ALPHABET[(value >>> (bits - 5)) & 31];
      bits -= 5;
    }
  }
  if (bits > 0) {
    output += BASE32_ALPHABET[(value << (5 - bits)) & 31];
  }
  return output;
}

export function base32Decode(encoded: string): Buffer {
  const clean = encoded.toUpperCase().replace(/=+$/, '').replace(/\s+/g, '');
  let bits = 0;
  let value = 0;
  const out: number[] = [];

  for (const char of clean) {
    const idx = BASE32_ALPHABET.indexOf(char);
    if (idx === -1) throw new Error('Invalid base32 character in TOTP secret');
    value = (value << 5) | idx;
    bits += 5;
    if (bits >= 8) {
      out.push((value >>> (bits - 8)) & 0xff);
      bits -= 8;
    }
  }
  return Buffer.from(out);
}

/**
 * Generates a TOTP seed.
 *
 * 20 bytes (160 bits) matches the HMAC-SHA1 block size recommended by RFC 4226 §4 and is what
 * every mainstream authenticator expects. Larger seeds are legal but some apps truncate them.
 */
export function generateTotpSecret(): Buffer {
  return randomBytes(20);
}

/** The RFC 6238 time step for an instant. Exported because replay prevention compares counters. */
export function totpCounterFor(date: Date, stepSeconds = TOTP_STEP_SECONDS): number {
  return Math.floor(Math.floor(date.getTime() / 1000) / stepSeconds);
}

/**
 * RFC 4226 §5.3: HMAC, dynamic truncation, modulo 10^digits.
 */
export function hotp(secret: Buffer, counter: number, digits = TOTP_DIGITS): string {
  const counterBuffer = Buffer.alloc(8);
  // Counter is a 64-bit big-endian integer. Written as two 32-bit halves because a JS number
  // cannot represent the full range exactly — the high half stays 0 until well past year 10000.
  counterBuffer.writeUInt32BE(Math.floor(counter / 0x100000000), 0);
  counterBuffer.writeUInt32BE(counter >>> 0, 4);

  const digest = createHmac(TOTP_ALGORITHM, secret).update(counterBuffer).digest();

  const offset = digest[digest.length - 1] & 0x0f;
  const binary =
    ((digest[offset] & 0x7f) << 24) |
    ((digest[offset + 1] & 0xff) << 16) |
    ((digest[offset + 2] & 0xff) << 8) |
    (digest[offset + 3] & 0xff);

  return (binary % 10 ** digits).toString().padStart(digits, '0');
}

/** The code for a given instant. */
export function totp(secret: Buffer, date: Date = new Date(), digits = TOTP_DIGITS): string {
  return hotp(secret, totpCounterFor(date), digits);
}

/**
 * Compares two codes without leaking timing information.
 *
 * A naive `===` on a 6-digit string is a weak oracle, but it is still an oracle, and it costs
 * nothing to avoid.
 */
function codesMatch(a: string, b: string): boolean {
  const bufA = Buffer.from(a, 'utf8');
  const bufB = Buffer.from(b, 'utf8');
  if (bufA.length !== bufB.length) return false;
  return timingSafeEqual(bufA, bufB);
}

export interface TotpVerification {
  /** The counter the submitted code matched, or null when nothing in the window matched. */
  counter: number | null;
}

/**
 * Verifies a submitted code against the accepted window and returns WHICH counter matched.
 *
 * <p>
 * Returning the counter rather than a boolean is what makes replay prevention possible: the
 * caller records it and requires the next accepted counter to be strictly greater. A boolean
 * would leave "was this exact code already used?" unanswerable.
 * </p>
 *
 * <p>
 * `minCounterExclusive` enforces that monotonicity here as well, so a caller cannot forget it.
 * Merely rejecting a repeat of the LAST counter would be insufficient: with a ±1 window, after
 * counter 101 is accepted, counter 100 is still inside the window and would otherwise be
 * replayable.
 * </p>
 */
export function verifyTotp(
  secret: Buffer,
  submittedCode: string,
  options: {
    at?: Date;
    window?: number;
    digits?: number;
    minCounterExclusive?: number | null;
  } = {},
): TotpVerification {
  const {
    at = new Date(),
    window = TOTP_WINDOW_STEPS,
    digits = TOTP_DIGITS,
    minCounterExclusive = null,
  } = options;

  // Reject anything not of the exact expected shape before doing HMAC work.
  if (!new RegExp(`^\\d{${digits}}$`).test(submittedCode)) {
    return { counter: null };
  }

  const current = totpCounterFor(at);

  for (let offset = -window; offset <= window; offset += 1) {
    const candidate = current + offset;
    if (candidate < 0) continue;
    if (minCounterExclusive !== null && candidate <= minCounterExclusive) continue;

    if (codesMatch(hotp(secret, candidate, digits), submittedCode)) {
      return { counter: candidate };
    }
  }
  return { counter: null };
}

/**
 * Builds the otpauth:// provisioning URI that authenticator apps scan.
 *
 * <p>
 * Format per the de-facto Key Uri Format spec:
 * {@code otpauth://totp/ISSUER:ACCOUNT?secret=...&issuer=...&algorithm=SHA1&digits=6&period=30}
 * </p>
 *
 * <p>
 * The label is deliberately human-readable — an email, optionally prefixed with the organization
 * NAME. Organization UUIDs are never included: the label is what the user sees in their
 * authenticator forever, and a raw uuid there is both unreadable and a small information leak
 * onto a device outside our control.
 * </p>
 *
 * <p>
 * algorithm/digits/period are stated explicitly even though they are the defaults. Some
 * authenticators (Microsoft's included) have historically defaulted differently when the
 * parameters are absent, producing codes that never match.
 * </p>
 */
export function buildOtpauthUri(params: {
  secret: Buffer;
  accountName: string;
  organizationName?: string | null;
  issuer?: string;
}): string {
  const issuer = params.issuer ?? 'Orqentra';

  const label = params.organizationName
    ? `${params.organizationName} · ${params.accountName}`
    : params.accountName;

  // encodeURIComponent leaves ':' alone, which would corrupt the issuer:account separator.
  const encodedLabel = encodeURIComponent(label).replace(/%3A/gi, '');

  const query = new URLSearchParams({
    secret: base32Encode(params.secret),
    issuer,
    algorithm: 'SHA1',
    digits: String(TOTP_DIGITS),
    period: String(TOTP_STEP_SECONDS),
  });

  return `otpauth://totp/${encodeURIComponent(issuer)}:${encodedLabel}?${query.toString()}`;
}

import {
  base32Decode,
  base32Encode,
  buildOtpauthUri,
  generateTotpSecret,
  hotp,
  totp,
  totpCounterFor,
  verifyTotp,
} from '../src/mfa/totp.js';

/**
 * The point of these tests is that our TOTP is checked against the PUBLISHED specification
 * vectors, not against itself. A hand-rolled security primitive is only defensible if its
 * correctness is demonstrable, and RFC 4226 Appendix D / RFC 6238 Appendix B are exactly that.
 */
describe('TOTP (RFC 4226 / RFC 6238)', () => {
  // RFC 4226 Appendix D uses the ASCII secret "12345678901234567890".
  const RFC_SECRET = Buffer.from('12345678901234567890', 'ascii');

  describe('HOTP — RFC 4226 Appendix D test vectors', () => {
    const expected = [
      '755224', '287082', '359152', '969429', '338314',
      '254676', '287922', '162583', '399871', '520489',
    ];

    it.each(expected.map((code, counter) => [counter, code]))(
      'counter %i produces %s',
      (counter, code) => {
        expect(hotp(RFC_SECRET, counter as number)).toBe(code);
      },
    );
  });

  describe('TOTP — RFC 6238 Appendix B test vectors (SHA-1)', () => {
    // The RFC's SHA-1 rows. Times are seconds since the Unix epoch; the RFC prints 8-digit codes,
    // so the last 6 are ours.
    const vectors: Array<[number, string]> = [
      [59, '287082'],
      [1111111109, '081804'],
      [1111111111, '050471'],
      [1234567890, '005924'],
      [2000000000, '279037'],
      [20000000000, '353130'],
    ];

    it.each(vectors)('time %i produces %s', (unixSeconds, code) => {
      expect(totp(RFC_SECRET, new Date(unixSeconds * 1000))).toBe(code);
    });
  });

  describe('base32', () => {
    it('round-trips arbitrary bytes', () => {
      const secret = generateTotpSecret();
      expect(base32Decode(base32Encode(secret)).equals(secret)).toBe(true);
    });

    it('encodes the RFC secret to the value authenticator apps expect', () => {
      // "12345678901234567890" in base32 — the canonical string used across TOTP documentation.
      expect(base32Encode(RFC_SECRET)).toBe('GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ');
    });

    it('produces no padding, which some authenticators reject', () => {
      expect(base32Encode(Buffer.from([1, 2, 3]))).not.toContain('=');
    });
  });

  describe('verification window', () => {
    const now = new Date(1_700_000_000_000);

    it('accepts the current step', () => {
      const code = totp(RFC_SECRET, now);
      expect(verifyTotp(RFC_SECRET, code, { at: now }).counter).toBe(totpCounterFor(now));
    });

    it('accepts one step early and one step late (clock drift)', () => {
      const previous = new Date(now.getTime() - 30_000);
      const next = new Date(now.getTime() + 30_000);

      expect(verifyTotp(RFC_SECRET, totp(RFC_SECRET, previous), { at: now }).counter)
        .toBe(totpCounterFor(previous));
      expect(verifyTotp(RFC_SECRET, totp(RFC_SECRET, next), { at: now }).counter)
        .toBe(totpCounterFor(next));
    });

    it('rejects two steps out — the window is ±1, not ±2', () => {
      const tooEarly = new Date(now.getTime() - 60_000);
      const tooLate = new Date(now.getTime() + 60_000);

      expect(verifyTotp(RFC_SECRET, totp(RFC_SECRET, tooEarly), { at: now }).counter).toBeNull();
      expect(verifyTotp(RFC_SECRET, totp(RFC_SECRET, tooLate), { at: now }).counter).toBeNull();
    });

    it('rejects malformed input without doing HMAC work', () => {
      for (const bad of ['', '12345', '1234567', 'abcdef', '12 34 56', '12345a']) {
        expect(verifyTotp(RFC_SECRET, bad, { at: now }).counter).toBeNull();
      }
    });

    it('rejects a code from a different secret', () => {
      const other = generateTotpSecret();
      expect(verifyTotp(RFC_SECRET, totp(other, now), { at: now }).counter).toBeNull();
    });
  });

  describe('monotonic replay prevention', () => {
    const now = new Date(1_700_000_000_000);
    const current = totpCounterFor(now);

    it('rejects re-use of the counter that was already accepted', () => {
      const code = totp(RFC_SECRET, now);
      expect(
        verifyTotp(RFC_SECRET, code, { at: now, minCounterExclusive: current }).counter,
      ).toBeNull();
    });

    it('rejects an OLDER in-window counter after a newer one was accepted', () => {
      // The case a "counter !== last" rule would wrongly allow: 101 has been used, and 100 is
      // still inside the ±1 window, so it must be refused on ordering rather than equality.
      const previous = new Date(now.getTime() - 30_000);
      const olderCode = totp(RFC_SECRET, previous);

      expect(verifyTotp(RFC_SECRET, olderCode, { at: now }).counter).toBe(current - 1);
      expect(
        verifyTotp(RFC_SECRET, olderCode, { at: now, minCounterExclusive: current }).counter,
      ).toBeNull();
    });

    it('still accepts a strictly newer counter', () => {
      const next = new Date(now.getTime() + 30_000);
      expect(
        verifyTotp(RFC_SECRET, totp(RFC_SECRET, next), { at: now, minCounterExclusive: current })
          .counter,
      ).toBe(current + 1);
    });

    it('accepts any window counter when the factor has never been used', () => {
      expect(
        verifyTotp(RFC_SECRET, totp(RFC_SECRET, now), { at: now, minCounterExclusive: null })
          .counter,
      ).toBe(current);
    });
  });

  describe('otpauth provisioning URI', () => {
    const secret = Buffer.from('12345678901234567890', 'ascii');

    it('is a standard otpauth://totp URI any compliant app can scan', () => {
      const uri = buildOtpauthUri({ secret, accountName: 'user@company.com' });

      expect(uri.startsWith('otpauth://totp/Orqentra:')).toBe(true);
      expect(uri).toContain('secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ');
      expect(uri).toContain('issuer=Orqentra');
      // Stated explicitly rather than left to the app's default, which has historically differed.
      expect(uri).toContain('algorithm=SHA1');
      expect(uri).toContain('digits=6');
      expect(uri).toContain('period=30');
    });

    it('uses a human-readable label with the organization name', () => {
      const uri = buildOtpauthUri({
        secret,
        accountName: 'user@company.com',
        organizationName: 'Integration Test Org',
      });
      expect(decodeURIComponent(uri)).toContain('Integration Test Org · user@company.com');
    });

    it('never puts an organization UUID in the label', () => {
      const uri = buildOtpauthUri({
        secret,
        accountName: 'user@company.com',
        organizationName: 'Integration Test Org',
      });
      expect(uri).not.toMatch(/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/i);
    });
  });

  describe('secret generation', () => {
    it('produces 160 bits, the size authenticators expect', () => {
      expect(generateTotpSecret()).toHaveLength(20);
    });

    it('does not repeat', () => {
      const seen = new Set(Array.from({ length: 50 }, () => generateTotpSecret().toString('hex')));
      expect(seen.size).toBe(50);
    });
  });
});

import {
  AuthError,
  requireOrganizationId,
  requireRole,
  parseBearerToken,
  safeAuthContext,
} from '../src/index.js';
import type { JwtPayload } from '../src/index.js';

function makePayload(overrides: Partial<JwtPayload> = {}): JwtPayload {
  return {
    sub: 'user-uuid-001',
    org: 'org-test-001',
    role: 'admin',
    iat: 1700000000,
    exp: 1700000900,
    ...overrides,
  };
}

describe('requireOrganizationId', () => {
  it('returns org when claim is present', () => {
    const result = requireOrganizationId(makePayload({ org: 'org-acme' }));
    expect(result).toBe('org-acme');
  });

  it('throws AuthError with code AUTH_ORG_MISSING when org is empty string', () => {
    expect(() => requireOrganizationId(makePayload({ org: '' }))).toThrow(AuthError);
    try {
      requireOrganizationId(makePayload({ org: '' }));
    } catch (err) {
      expect(err).toBeInstanceOf(AuthError);
      expect((err as AuthError).code).toBe('AUTH_ORG_MISSING');
    }
  });

  it('throws AuthError when org claim is missing at runtime (cast to bypass TS)', () => {
    const payload = makePayload() as unknown as Record<string, unknown>;
    delete payload['org'];
    expect(() => requireOrganizationId(payload as unknown as JwtPayload)).toThrow(AuthError);
    try {
      requireOrganizationId(payload as unknown as JwtPayload);
    } catch (err) {
      expect((err as AuthError).code).toBe('AUTH_ORG_MISSING');
    }
  });
});

describe('requireRole', () => {
  it('does not throw when role is in the allowed list', () => {
    expect(() =>
      requireRole(makePayload({ role: 'admin' }), ['admin', 'operator']),
    ).not.toThrow();
  });

  it('does not throw for a single-element allowed list that matches', () => {
    expect(() => requireRole(makePayload({ role: 'viewer' }), ['viewer'])).not.toThrow();
  });

  it('throws AuthError with code AUTH_INSUFFICIENT_ROLE when role is not allowed', () => {
    expect(() =>
      requireRole(makePayload({ role: 'viewer' }), ['admin', 'operator']),
    ).toThrow(AuthError);
    try {
      requireRole(makePayload({ role: 'viewer' }), ['admin', 'operator']);
    } catch (err) {
      expect(err).toBeInstanceOf(AuthError);
      expect((err as AuthError).code).toBe('AUTH_INSUFFICIENT_ROLE');
      expect((err as AuthError).message).toContain('viewer');
      expect((err as AuthError).message).toContain('admin');
    }
  });

  it('throws when role is empty string and allowed list is non-empty', () => {
    expect(() =>
      requireRole(makePayload({ role: '' }), ['admin']),
    ).toThrow(AuthError);
  });

  it('throws when allowed list is empty', () => {
    expect(() => requireRole(makePayload({ role: 'admin' }), [])).toThrow(AuthError);
  });
});

describe('parseBearerToken', () => {
  it('returns the token from a valid Bearer header', () => {
    const token = 'eyJhbGciOiJSUzI1NiJ9.payload.sig';
    expect(parseBearerToken(`Bearer ${token}`)).toBe(token);
  });

  it('is case-insensitive on the Bearer scheme', () => {
    const token = 'mytoken';
    expect(parseBearerToken(`bearer ${token}`)).toBe(token);
    expect(parseBearerToken(`BEARER ${token}`)).toBe(token);
  });

  it('throws AUTH_TOKEN_MISSING for an empty header', () => {
    try {
      parseBearerToken('');
    } catch (err) {
      expect(err).toBeInstanceOf(AuthError);
      expect((err as AuthError).code).toBe('AUTH_TOKEN_MISSING');
    }
  });

  it('throws AUTH_TOKEN_MISSING for a header with no space', () => {
    try {
      parseBearerToken('BearerNoSpace');
    } catch (err) {
      expect(err).toBeInstanceOf(AuthError);
      expect((err as AuthError).code).toBe('AUTH_TOKEN_MISSING');
    }
  });

  it('throws AUTH_TOKEN_INVALID for a non-Bearer scheme', () => {
    try {
      parseBearerToken('Basic dXNlcjpwYXNz');
    } catch (err) {
      expect(err).toBeInstanceOf(AuthError);
      expect((err as AuthError).code).toBe('AUTH_TOKEN_INVALID');
    }
  });

  it('throws AUTH_TOKEN_INVALID when token part is missing after Bearer', () => {
    try {
      parseBearerToken('Bearer ');
    } catch (err) {
      expect(err).toBeInstanceOf(AuthError);
      expect((err as AuthError).code).toBe('AUTH_TOKEN_INVALID');
    }
  });
});

describe('safeAuthContext', () => {
  it('returns sub, org, role, and exp', () => {
    const payload = makePayload({
      sub: 'user-001',
      org: 'org-001',
      role: 'operator',
      exp: 1700000900,
    });
    const ctx = safeAuthContext(payload);
    expect(ctx.sub).toBe('user-001');
    expect(ctx.org).toBe('org-001');
    expect(ctx.role).toBe('operator');
    expect(ctx.exp).toBe(1700000900);
  });

  it('does not include iat in the safe context', () => {
    const payload = makePayload({ iat: 1700000000 });
    const ctx = safeAuthContext(payload);
    expect(Object.keys(ctx)).not.toContain('iat');
  });

  it('does not include any token string or secret field', () => {
    const payload = makePayload();
    const ctx = safeAuthContext(payload) as unknown as Record<string, unknown>;
    const keys = Object.keys(ctx);
    const sensitiveKeys = ['token', 'accessToken', 'refreshToken', 'password', 'secret', 'credential', 'hash'];
    sensitiveKeys.forEach((key) => {
      expect(keys).not.toContain(key);
    });
  });

  it('contains exactly the expected keys', () => {
    const ctx = safeAuthContext(makePayload());
    expect(Object.keys(ctx).sort()).toEqual(['exp', 'org', 'role', 'sub'].sort());
  });

  it('sets exp to undefined when not present in payload', () => {
    const payload: JwtPayload = { sub: 'u', org: 'o', role: 'r' };
    const ctx = safeAuthContext(payload);
    expect(ctx.exp).toBeUndefined();
  });
});

describe('AuthError', () => {
  it('is an instance of Error', () => {
    const err = new AuthError('AUTH_TOKEN_MISSING', 'test');
    expect(err).toBeInstanceOf(Error);
  });

  it('has the correct name', () => {
    const err = new AuthError('AUTH_TOKEN_INVALID', 'test');
    expect(err.name).toBe('AuthError');
  });

  it('exposes the code field', () => {
    const err = new AuthError('AUTH_INSUFFICIENT_ROLE', 'test');
    expect(err.code).toBe('AUTH_INSUFFICIENT_ROLE');
  });
});

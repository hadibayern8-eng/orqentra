import { generateKeyPairSync, KeyObject, randomUUID, sign as cryptoSign, createHmac } from 'node:crypto';
import { Logger } from '@nestjs/common';
import { sign as jwtSign } from 'jsonwebtoken';
import {
  ServiceTokenRejection,
  ServiceTokenVerification,
  ServiceTokenVerifier,
  ServiceTokenVerifierConfigError,
} from './service-token-verifier';

/**
 * Item 12, S3a — the orqentra-ingest service-token verifier.
 *
 * Tokens are built two ways. `mintLikeIam` drives jsonwebtoken's sign() with the EXACT options
 * orqentra-iam's ServicePrincipalService uses, so the positive case proves compatibility with the real
 * issuer's library path rather than with a hand-written imitation. `rawToken` assembles header,
 * payload and signature byte-by-byte, which is the only way to express what no honest signer
 * produces: duplicate member names, `alg: none`, an HS256 token keyed with the public PEM, a claim of
 * the wrong primitive type.
 */

const ISSUER = 'https://iam.orqentra.test';
const ORG = '00000000-0000-0000-0000-000000000001';
const OTHER_ORG = '5b1d4a8e-2f6c-4d3a-9e7b-1c2d3e4f5a6b';
const CLIENT_ID = 'orqentra-api-dispatcher';
// A fixed clock: 2026-09-28T12:00:00Z. Every lifetime boundary below is relative to it.
const NOW_MS = Date.UTC(2026, 8, 28, 12, 0, 0);
const NOW = Math.floor(NOW_MS / 1000);

let iamPrivateKey: KeyObject;
let iamPublicPem: string;
let iamPrivatePem: string;
let otherPrivateKey: KeyObject;

beforeAll(() => {
  const iam = generateKeyPairSync('rsa', { modulusLength: 2048 });
  iamPrivateKey = iam.privateKey;
  iamPublicPem = iam.publicKey.export({ type: 'spki', format: 'pem' }).toString();
  iamPrivatePem = iam.privateKey.export({ type: 'pkcs8', format: 'pem' }).toString();
  otherPrivateKey = generateKeyPairSync('rsa', { modulusLength: 2048 }).privateKey;
});

function verifier(): ServiceTokenVerifier {
  return new ServiceTokenVerifier({ publicKeyPem: iamPublicPem, issuer: ISSUER, now: () => NOW_MS });
}

function liveVerifier(): ServiceTokenVerifier {
  return new ServiceTokenVerifier({ publicKeyPem: iamPublicPem, issuer: ISSUER });
}

/** jsonwebtoken sign() with ServicePrincipalService.mint()'s exact payload and options. */
function mintLikeIam(organizationId = ORG, expiresIn = 300): string {
  return jwtSign(
    {
      sub: CLIENT_ID,
      org: organizationId,
      token_use: 'service',
      scope: 'events:publish',
      jti: randomUUID(),
    },
    iamPrivateKey,
    {
      algorithm: 'RS256',
      expiresIn,
      audience: 'orqentra-ingest',
      issuer: ISSUER,
      mutatePayload: false,
    },
  );
}

type Claims = Record<string, unknown>;

function validClaims(overrides: Claims = {}): Claims {
  return {
    sub: CLIENT_ID,
    org: ORG,
    token_use: 'service',
    scope: 'events:publish',
    jti: randomUUID(),
    iat: NOW - 10,
    exp: NOW + 290,
    aud: 'orqentra-ingest',
    iss: ISSUER,
    ...overrides,
  };
}

/** Removes the named claims entirely (JSON.stringify drops undefined). */
function without(...names: string[]): Claims {
  const claims = validClaims();
  for (const name of names) {
    delete claims[name];
  }
  return claims;
}

const b64 = (text: string) => Buffer.from(text, 'utf8').toString('base64url');

function rawToken(
  payloadText: string,
  {
    headerText = JSON.stringify({ alg: 'RS256', typ: 'JWT' }),
    signWith = 'iam' as 'iam' | 'other' | 'none' | 'hs256-public-pem' | 'rs384' | 'ps256',
  } = {},
): string {
  const signingInput = `${b64(headerText)}.${b64(payloadText)}`;
  const data = Buffer.from(signingInput);
  let signature: Buffer;
  switch (signWith) {
    case 'iam':
      signature = cryptoSign('sha256', data, iamPrivateKey);
      break;
    case 'other':
      signature = cryptoSign('sha256', data, otherPrivateKey);
      break;
    case 'rs384':
      signature = cryptoSign('sha384', data, iamPrivateKey);
      break;
    case 'ps256':
      signature = cryptoSign('sha256', data, {
        key: iamPrivateKey,
        padding: 6, // RSA_PKCS1_PSS_PADDING
        saltLength: 32,
      });
      break;
    case 'hs256-public-pem':
      // The classic key-confusion forgery: HMAC keyed with the verifier's own PUBLIC key text.
      signature = createHmac('sha256', iamPublicPem).update(signingInput).digest();
      break;
    case 'none':
      return `${signingInput}.`;
  }
  return `${signingInput}.${signature.toString('base64url')}`;
}

function signed(claims: Claims, opts?: Parameters<typeof rawToken>[1]): string {
  return rawToken(JSON.stringify(claims), opts);
}

function expectRejected(result: ServiceTokenVerification, rejection: ServiceTokenRejection): void {
  expect(result).toEqual({ ok: false, rejection });
}

describe('ServiceTokenVerifier — accepts exactly the service token IAM mints', () => {
  it('accepts a token minted with IAM’s own signing options and returns only checked primitives', () => {
    // jsonwebtoken stamps iat/exp from the real clock, exactly as IAM's signer does, so this case
    // verifies on the real clock too rather than adding an iat IAM never sends.
    const token = mintLikeIam();
    const { exp } = JSON.parse(Buffer.from(token.split('.')[1], 'base64url').toString()) as { exp: number };
    const result = liveVerifier().verify(token);
    expect(result.ok).toBe(true);
    if (!result.ok) return;
    expect(result.principal.organizationId).toBe(ORG);
    expect(result.principal.subject).toBe(CLIENT_ID);
    expect(typeof result.principal.tokenId).toBe('string');
    expect(result.principal.tokenId.length).toBeGreaterThan(0);
    expect(result.principal.expiresAt.getTime()).toBe(exp * 1000);
    expect(Object.isFrozen(result.principal)).toBe(true);
    expect(Object.keys(result.principal).sort()).toEqual(
      ['expiresAt', 'organizationId', 'subject', 'tokenId'],
    );
  });

  it('accepts a byte-assembled token with the full claim set', () => {
    expect(verifier().verify(signed(validClaims())).ok).toBe(true);
  });

  it('accepts a v4 organization id as well as the seeded all-zero form', () => {
    expect(liveVerifier().verify(mintLikeIam(OTHER_ORG)).ok).toBe(true);
  });

  it('honours an nbf that has already passed', () => {
    expect(verifier().verify(signed(validClaims({ nbf: NOW - 1 }))).ok).toBe(true);
    expect(verifier().verify(signed(validClaims({ nbf: NOW }))).ok).toBe(true);
  });
});

describe('ServiceTokenVerifier — algorithm and signature', () => {
  it('rejects alg=none with no signature', () => {
    const token = signed(validClaims(), {
      headerText: JSON.stringify({ alg: 'none', typ: 'JWT' }),
      signWith: 'none',
    });
    expectRejected(verifier().verify(token), ServiceTokenRejection.Signature);
  });

  it('rejects an RS256 header whose signature segment is empty', () => {
    expectRejected(
      verifier().verify(signed(validClaims(), { signWith: 'none' })),
      ServiceTokenRejection.Signature,
    );
  });

  it('rejects HS256 keyed with the public PEM (key-confusion forgery)', () => {
    const token = signed(validClaims(), {
      headerText: JSON.stringify({ alg: 'HS256', typ: 'JWT' }),
      signWith: 'hs256-public-pem',
    });
    expectRejected(verifier().verify(token), ServiceTokenRejection.Signature);
  });

  it('rejects RS384 and PS256 even when signed by the genuine IAM key', () => {
    const rs384 = signed(validClaims(), {
      headerText: JSON.stringify({ alg: 'RS384', typ: 'JWT' }),
      signWith: 'rs384',
    });
    const ps256 = signed(validClaims(), {
      headerText: JSON.stringify({ alg: 'PS256', typ: 'JWT' }),
      signWith: 'ps256',
    });
    expectRejected(verifier().verify(rs384), ServiceTokenRejection.Signature);
    expectRejected(verifier().verify(ps256), ServiceTokenRejection.Signature);
  });

  it('rejects a token signed by any key other than IAM’s', () => {
    expectRejected(
      verifier().verify(signed(validClaims(), { signWith: 'other' })),
      ServiceTokenRejection.Signature,
    );
  });

  it('rejects a genuine token whose payload was altered after signing', () => {
    const [header, , signature] = mintLikeIam().split('.');
    const forged = `${header}.${b64(JSON.stringify(validClaims({ org: OTHER_ORG })))}.${signature}`;
    expectRejected(verifier().verify(forged), ServiceTokenRejection.Signature);
  });
});

describe('ServiceTokenVerifier — lifetime (zero clock tolerance)', () => {
  it('rejects a token one second past exp, and at exactly exp', () => {
    expectRejected(verifier().verify(signed(validClaims({ exp: NOW - 1 }))), ServiceTokenRejection.Expired);
    expectRejected(verifier().verify(signed(validClaims({ exp: NOW }))), ServiceTokenRejection.Expired);
  });

  it('accepts a token one second before exp', () => {
    expect(verifier().verify(signed(validClaims({ exp: NOW + 1 }))).ok).toBe(true);
  });

  it('rejects a token that is not yet valid, even by one second', () => {
    expectRejected(
      verifier().verify(signed(validClaims({ nbf: NOW + 1 }))),
      ServiceTokenRejection.NotYetValid,
    );
    expectRejected(
      verifier().verify(signed(validClaims({ nbf: NOW + 3600 }))),
      ServiceTokenRejection.NotYetValid,
    );
  });

  it('rejects a token with no exp — a token that never expires is not a service token', () => {
    expectRejected(verifier().verify(signed(without('exp'))), ServiceTokenRejection.Lifetime);
  });

  it('rejects a token with no iat', () => {
    expectRejected(verifier().verify(signed(without('iat'))), ServiceTokenRejection.Lifetime);
  });

  it.each([
    ['exp as a numeric string', { exp: String(NOW + 290) }],
    ['exp as null', { exp: null }],
    ['iat as a string', { iat: String(NOW) }],
    ['nbf as a string', { nbf: String(NOW - 1) }],
    ['nbf as null', { nbf: null }],
  ])('rejects %s', (_label, overrides) => {
    expectRejected(verifier().verify(signed(validClaims(overrides))), ServiceTokenRejection.Lifetime);
  });

  it('uses the real clock when none is injected', () => {
    const live = new ServiceTokenVerifier({ publicKeyPem: iamPublicPem, issuer: ISSUER });
    const nowSeconds = Math.floor(Date.now() / 1000);
    expect(live.verify(signed(validClaims({ iat: nowSeconds, exp: nowSeconds + 300 }))).ok).toBe(true);
    expectRejected(
      live.verify(signed(validClaims({ iat: nowSeconds - 600, exp: nowSeconds - 300 }))),
      ServiceTokenRejection.Expired,
    );
  });
});

describe('ServiceTokenVerifier — issuer', () => {
  it('rejects a missing issuer', () => {
    expectRejected(verifier().verify(signed(without('iss'))), ServiceTokenRejection.Issuer);
  });

  it.each([
    ['another issuer', 'https://evil.example'],
    ['a trailing slash', `${ISSUER}/`],
    ['different case', ISSUER.toUpperCase()],
    ['trailing whitespace', `${ISSUER} `],
    ['an array containing the issuer', [ISSUER]],
  ])('rejects %s', (_label, iss) => {
    expectRejected(verifier().verify(signed(validClaims({ iss }))), ServiceTokenRejection.Issuer);
  });
});

describe('ServiceTokenVerifier — audience is the single exact string orqentra-ingest', () => {
  it('rejects a missing audience', () => {
    expectRejected(verifier().verify(signed(without('aud'))), ServiceTokenRejection.Audience);
  });

  it.each([
    ['another service', 'orqentra-api'],
    ['IAM', 'orqentra-iam'],
    ['a trailing slash', 'orqentra-ingest/'],
    ['upper case', 'ORQENTRA-INGEST'],
    ['mixed case', 'Orqentra-Ingest'],
    ['a leading space', ' orqentra-ingest'],
    ['a trailing space', 'orqentra-ingest '],
    ['a URL form', 'https://orqentra-ingest'],
    ['the empty string', ''],
  ])('rejects %s', (_label, aud) => {
    expectRejected(verifier().verify(signed(validClaims({ aud }))), ServiceTokenRejection.Audience);
  });

  it.each([
    ['a one-element array', ['orqentra-ingest']],
    ['an array led by ingest', ['orqentra-ingest', 'orqentra-api']],
    ['an array trailed by ingest', ['orqentra-api', 'orqentra-ingest']],
    ['a duplicated array', ['orqentra-ingest', 'orqentra-ingest']],
  ])('rejects an audience ARRAY even when it contains orqentra-ingest: %s', (_label, aud) => {
    expectRejected(verifier().verify(signed(validClaims({ aud }))), ServiceTokenRejection.Audience);
  });
});

describe('ServiceTokenVerifier — token_use is exactly one claim, exactly "service"', () => {
  it('rejects a missing token_use', () => {
    expectRejected(verifier().verify(signed(without('token_use'))), ServiceTokenRejection.TokenUse);
  });

  it.each([
    ['user', 'user'],
    ['Service', 'Service'],
    ['SERVICE', 'SERVICE'],
    ['a trailing space', 'service '],
    ['the empty string', ''],
    ['an array', ['service']],
    ['an array of two', ['service', 'service']],
    ['a mixed array', ['service', 'user']],
    ['a boolean', true],
  ])('rejects token_use as %s', (_label, token_use) => {
    expectRejected(verifier().verify(signed(validClaims({ token_use }))), ServiceTokenRejection.TokenUse);
  });

  it('rejects a DUPLICATED token_use member, whichever value comes last', () => {
    // JSON.parse would silently keep the last one; this boundary refuses the ambiguity instead.
    const base = JSON.stringify(validClaims()).slice(0, -1);
    const lastIsService = `${base},"token_use":"user","token_use":"service"}`.replace(
      '"token_use":"service",',
      '',
    );
    const lastIsUser = `${base},"token_use":"user"}`;
    expectRejected(verifier().verify(rawToken(lastIsService)), ServiceTokenRejection.Malformed);
    expectRejected(verifier().verify(rawToken(lastIsUser)), ServiceTokenRejection.Malformed);
  });

  it('rejects a duplicate spelled with a unicode escape', () => {
    const base = JSON.stringify(validClaims()).slice(0, -1);
    expectRejected(
      verifier().verify(rawToken(`${base},"token\\u005fuse":"service"}`)),
      ServiceTokenRejection.Malformed,
    );
  });
});

describe('ServiceTokenVerifier — scope is exactly events:publish', () => {
  it('rejects a missing scope', () => {
    expectRejected(verifier().verify(signed(without('scope'))), ServiceTokenRejection.Scope);
  });

  it.each([
    ['another scope', 'events:read'],
    ['a space-delimited list', 'events:publish events:read'],
    ['a list with the scope second', 'events:read events:publish'],
    ['upper case', 'EVENTS:PUBLISH'],
    ['a trailing space', 'events:publish '],
    ['a wildcard', 'events:*'],
    ['the empty string', ''],
    ['an array', ['events:publish']],
    ['an object', { 'events:publish': true }],
  ])('rejects scope as %s', (_label, scope) => {
    expectRejected(verifier().verify(signed(validClaims({ scope }))), ServiceTokenRejection.Scope);
  });
});

describe('ServiceTokenVerifier — organization', () => {
  it('rejects a missing org', () => {
    expectRejected(verifier().verify(signed(without('org'))), ServiceTokenRejection.Organization);
  });

  it.each([
    ['upper case (IAM accepts it on the request, ingest refuses it here)', ORG.toUpperCase().replace(/0/g, 'A')],
    ['one upper-case hex digit', '5B1d4a8e-2f6c-4d3a-9e7b-1c2d3e4f5a6b'],
    ['braces', `{${ORG}}`],
    ['no hyphens', ORG.replace(/-/g, '')],
    ['a leading space', ` ${ORG}`],
    ['a trailing newline', `${ORG}\n`],
    ['a URN', `urn:uuid:${ORG}`],
    ['too short', ORG.slice(0, -1)],
    ['a non-hex digit', '00000000-0000-0000-0000-00000000000g'],
    ['the empty string', ''],
    ['a number', 1],
    ['an array', [ORG]],
    ['an object', { id: ORG }],
    ['null', null],
  ])('rejects org as %s', (_label, org) => {
    expectRejected(verifier().verify(signed(validClaims({ org }))), ServiceTokenRejection.Organization);
  });
});

describe('ServiceTokenVerifier — subject and token id', () => {
  it.each([
    ['missing', undefined],
    ['empty', ''],
    ['a number', 7],
    ['an array', [CLIENT_ID]],
  ])('rejects sub %s', (_label, sub) => {
    expectRejected(verifier().verify(signed(validClaims({ sub }))), ServiceTokenRejection.Subject);
  });

  it.each([
    ['missing', undefined],
    ['empty', ''],
    ['a number', 42],
  ])('rejects jti %s', (_label, jti) => {
    expectRejected(verifier().verify(signed(validClaims({ jti }))), ServiceTokenRejection.TokenId);
  });
});

describe('ServiceTokenVerifier — a human token is never a service token', () => {
  it('rejects a real human access token (both audiences, token_use user, role)', () => {
    const human = jwtSign(
      { sub: randomUUID(), org: ORG, role: 'admin', token_use: 'user', jti: randomUUID() },
      iamPrivateKey,
      { algorithm: 'RS256', expiresIn: 900, audience: ['orqentra-api', 'orqentra-iam'], issuer: ISSUER },
    );
    const live = new ServiceTokenVerifier({ publicKeyPem: iamPublicPem, issuer: ISSUER });
    expectRejected(live.verify(human), ServiceTokenRejection.Audience);
  });

  it('rejects a human claim shape even when re-aimed at orqentra-ingest', () => {
    const reaimed = validClaims({ role: 'admin', token_use: 'user', amr: ['pwd', 'otp'] });
    delete reaimed.scope;
    expectRejected(verifier().verify(signed(reaimed)), ServiceTokenRejection.TokenUse);
  });

  it.each([
    ['role', { role: 'admin' }],
    ['platform_role', { platform_role: 'super_admin' }],
    ['amr', { amr: ['pwd'] }],
    ['role set to null', { role: null }],
  ])('rejects an otherwise valid service token that carries %s', (_label, overrides) => {
    expectRejected(verifier().verify(signed(validClaims(overrides))), ServiceTokenRejection.ForbiddenClaim);
  });
});

describe('ServiceTokenVerifier — malformed input never throws', () => {
  it.each([
    ['undefined', undefined],
    ['null', null],
    ['a number', 123],
    ['an object', { token: 'x' }],
    ['the empty string', ''],
    ['one segment', 'abc'],
    ['two segments', 'abc.def'],
    ['four segments', 'a.b.c.d'],
    ['a Bearer prefix', `Bearer ${'x'.repeat(20)}.y.z`],
    ['non-base64url characters', 'ab+c.de/f.gh='],
    ['a header that is not JSON', `${b64('not json')}.${b64('{}')}.sig`],
    ['a payload that is not JSON', `${b64('{"alg":"RS256"}')}.${b64('nope')}.sig`],
    ['a JSON string payload', `${b64('{"alg":"RS256"}')}.${b64('"a string"')}.sig`],
    ['a JSON array payload', `${b64('{"alg":"RS256"}')}.${b64('[1,2]')}.sig`],
    ['a JSON null header', `${b64('null')}.${b64('{}')}.sig`],
  ])('classifies %s as malformed', (_label, token) => {
    expectRejected(verifier().verify(token), ServiceTokenRejection.Malformed);
  });

  it('refuses an oversized token before decoding it', () => {
    const padding = 'x'.repeat(9000);
    const token = signed(validClaims({ padding }));
    expect(token.length).toBeGreaterThan(8192);
    expectRejected(verifier().verify(token), ServiceTokenRejection.Malformed);
  });

  it('rejects a header that declares alg twice', () => {
    const token = signed(validClaims(), { headerText: '{"alg":"none","alg":"RS256","typ":"JWT"}' });
    expectRejected(verifier().verify(token), ServiceTokenRejection.Malformed);
  });
});

describe('ServiceTokenVerifier — rejected claim values never leave the verifier', () => {
  const CANARY = 'CANARY-7f3e91';

  // Keys are generated in beforeAll, after this table is built, so each row holds the claims and
  // the token is signed inside the test.
  const hostile: Array<[string, Claims, 'iam' | 'other', string | null]> = [
    ['aud', { aud: `${CANARY}-aud` }, 'iam', null],
    ['aud array', { aud: ['orqentra-ingest', `${CANARY}-aud`] }, 'iam', null],
    ['iss', { iss: `${CANARY}-iss` }, 'iam', null],
    ['scope', { scope: `${CANARY}-scope` }, 'iam', null],
    ['org', { org: `${CANARY}-org` }, 'iam', null],
    ['token_use', { token_use: `${CANARY}-token_use` }, 'iam', null],
    ['jti', { jti: 99, sub: `${CANARY}-sub-is-fine-but-jti-is-not` }, 'iam', null],
    ['forged signature', { aud: `${CANARY}-aud` }, 'other', null],
    ['header kid', {}, 'other', JSON.stringify({ alg: 'RS256', kid: `${CANARY}-kid`, typ: 'JWT' })],
  ];

  it.each(hostile)('a hostile %s value reaches no log, no result and no exception', (_label, overrides, signWith, headerText) => {
    const captured: string[] = [];
    const capture = (...args: unknown[]) => {
      captured.push(args.map((a) => (typeof a === 'string' ? a : JSON.stringify(a))).join(' '));
    };
    const spies = [
      jest.spyOn(console, 'log').mockImplementation(capture),
      jest.spyOn(console, 'info').mockImplementation(capture),
      jest.spyOn(console, 'warn').mockImplementation(capture),
      jest.spyOn(console, 'error').mockImplementation(capture),
      jest.spyOn(console, 'debug').mockImplementation(capture),
      jest.spyOn(Logger.prototype, 'log').mockImplementation(capture),
      jest.spyOn(Logger.prototype, 'warn').mockImplementation(capture),
      jest.spyOn(Logger.prototype, 'error').mockImplementation(capture),
      jest.spyOn(Logger.prototype, 'debug').mockImplementation(capture),
      jest.spyOn(Logger.prototype, 'verbose').mockImplementation(capture),
      jest.spyOn(Logger, 'log').mockImplementation(capture),
      jest.spyOn(Logger, 'warn').mockImplementation(capture),
      jest.spyOn(Logger, 'error').mockImplementation(capture),
      jest.spyOn(process.stdout, 'write').mockImplementation((chunk: unknown) => {
        capture(String(chunk));
        return true;
      }),
      jest.spyOn(process.stderr, 'write').mockImplementation((chunk: unknown) => {
        capture(String(chunk));
        return true;
      }),
    ];

    const token = signed(validClaims(overrides), headerText ? { signWith, headerText } : { signWith });
    // Non-vacuity: the canary really is inside the token handed to the verifier.
    const [h, p] = token.split('.');
    expect(Buffer.from(h, 'base64url').toString() + Buffer.from(p, 'base64url').toString()).toContain(CANARY);
    let result: ServiceTokenVerification | undefined;
    let thrown: unknown;
    try {
      result = verifier().verify(token);
    } catch (error) {
      thrown = error;
    } finally {
      spies.forEach((s) => s.mockRestore());
    }

    expect(thrown).toBeUndefined();
    expect(result?.ok).toBe(false);
    expect(Object.keys(result as object).sort()).toEqual(['ok', 'rejection']);
    expect(Object.values(ServiceTokenRejection)).toContain((result as { rejection: string }).rejection);
    expect(JSON.stringify(result)).not.toContain(CANARY);
    expect(String(result)).not.toContain(CANARY);
    expect(captured.join('\n')).not.toContain(CANARY);
    expect(captured).toEqual([]);
  });
});

describe('ServiceTokenVerifier — construction refuses unsafe configuration', () => {
  const PEM_CANARY = 'CANARY-pem-4c1d';

  it('refuses private key material, even though a public key could be derived from it', () => {
    expect(() => new ServiceTokenVerifier({ publicKeyPem: iamPrivatePem, issuer: ISSUER })).toThrow(
      'Service-token verifier must be given a PUBLIC key; private key material was supplied.',
    );
  });

  it('refuses an RSA private key in the PKCS#1 spelling', () => {
    const pkcs1 = iamPrivateKey.export({ type: 'pkcs1', format: 'pem' }).toString();
    expect(pkcs1).toContain('RSA PRIVATE KEY');
    expect(() => new ServiceTokenVerifier({ publicKeyPem: pkcs1, issuer: ISSUER })).toThrow(
      'Service-token verifier must be given a PUBLIC key; private key material was supplied.',
    );
  });

  it('refuses a non-RSA public key', () => {
    const ec = generateKeyPairSync('ec', { namedCurve: 'P-256' })
      .publicKey.export({ type: 'spki', format: 'pem' })
      .toString();
    expect(() => new ServiceTokenVerifier({ publicKeyPem: ec, issuer: ISSUER })).toThrow(
      'Service-token verifier requires an RSA public key.',
    );
  });

  it('refuses an RSA key below 2048 bits', () => {
    const weak = generateKeyPairSync('rsa', { modulusLength: 1024 })
      .publicKey.export({ type: 'spki', format: 'pem' })
      .toString();
    expect(() => new ServiceTokenVerifier({ publicKeyPem: weak, issuer: ISSUER })).toThrow(
      'Service-token verifier requires an RSA key of at least 2048 bits.',
    );
  });

  it.each([
    ['empty', ''],
    ['garbage', `-----BEGIN PUBLIC KEY-----\n${PEM_CANARY}\n-----END PUBLIC KEY-----`],
    ['not a string', 42],
  ])('refuses a %s public key without echoing it', (_label, pem) => {
    let error: unknown;
    try {
      new ServiceTokenVerifier({ publicKeyPem: pem as string, issuer: ISSUER });
    } catch (e) {
      error = e;
    }
    expect(error).toBeInstanceOf(ServiceTokenVerifierConfigError);
    expect(String((error as Error).message)).not.toContain(PEM_CANARY);
    expect(String((error as Error).stack)).not.toContain(PEM_CANARY);
  });

  it.each([
    ['empty', ''],
    ['not a string', undefined],
  ])('refuses an %s issuer', (_label, issuer) => {
    expect(() => new ServiceTokenVerifier({ publicKeyPem: iamPublicPem, issuer: issuer as string })).toThrow(
      'Service-token verifier requires a non-empty issuer.',
    );
  });
});

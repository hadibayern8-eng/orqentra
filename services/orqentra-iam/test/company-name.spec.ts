import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

import {
  COMPANY_NAME_MAX_LENGTH,
  companyNameSqlNormalized,
  normalizeCompanyName,
} from '../src/common/company-name';

interface Vector {
  name: string;
  input: string;
  expected: string;
}

const VECTORS_PATH = resolve(
  __dirname,
  '../../../contracts/company-name-normalization.vectors.json',
);

const vectors: Vector[] = JSON.parse(readFileSync(VECTORS_PATH, 'utf8')).vectors;

describe('normalizeCompanyName - shared parity vectors', () => {
  // The same file is asserted from C# by CompanyNameParityTests. Neither side is allowed to hold
  // a private expectation: the vectors are the contract between them.
  it('loads the shared vector file', () => {
    expect(vectors.length).toBeGreaterThan(20);
  });

  it.each(vectors.map((v) => [v.name, v.input, v.expected] as const))(
    'vector: %s',
    (_name, input, expected) => {
      expect(normalizeCompanyName(input)).toBe(expected);
    },
  );

  it('is idempotent for every vector', () => {
    // A normalizer that changes its own output would make the stored key depend on how many times
    // it happened to be applied.
    for (const v of vectors) {
      const once = normalizeCompanyName(v.input);
      expect(normalizeCompanyName(once)).toBe(once);
    }
  });
});

describe('normalizeCompanyName - properties that carry the security argument', () => {
  it('does not collapse distinct companies onto one key', () => {
    // Each pair is two DIFFERENT companies. If any pair normalized alike, both would become
    // unresolvable at login, so over-eager normalization is an availability defect.
    const distinct: [string, string][] = [
      ['Muller', 'Müller'],
      ['Acme', 'Acme Ltd'],
      ['Acme', 'Acme.'],
      ['Acme-Corp', 'Acme Corp'],
      ['Nordwind', 'Nord Wind'],
    ];
    for (const [a, b] of distinct) {
      expect(normalizeCompanyName(a)).not.toBe(normalizeCompanyName(b));
    }
  });

  it('treats case and spacing variants of one company as the same key', () => {
    const same = ['Acme Corp', 'ACME CORP', '  acme   corp  ', 'AcMe\tCorp'];
    const keys = new Set(same.map(normalizeCompanyName));
    expect(keys.size).toBe(1);
  });

  it('caps input length at the documented bound', () => {
    expect(COMPANY_NAME_MAX_LENGTH).toBe(200);
  });
});

describe('companyNameSqlNormalized', () => {
  it('collapses whitespace before trimming', () => {
    // btrim() with no character argument strips spaces only. Trimming first would leave a leading
    // tab for the collapse to turn into a leading space, and that space would never come off.
    //
    // The collapse must therefore be NESTED INSIDE btrim so it evaluates first — which is the
    // opposite of the order the two names read in, hence the explicit assertion.
    expect(companyNameSqlNormalized('o.name')).toContain('btrim(regexp_replace(');
  });

  it('embeds the column reference it was given', () => {
    expect(companyNameSqlNormalized('o.name')).toContain('o.name');
  });
});

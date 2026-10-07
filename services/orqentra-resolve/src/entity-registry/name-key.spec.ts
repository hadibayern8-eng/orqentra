import { readFileSync } from 'fs';
import { resolve } from 'path';
import { entityNameKey } from './name-key';

/**
 * S13-3 / D-S13-5 — the name key is the company-name normalizer REUSED UNCHANGED, pinned by the SAME shared vectors
 * IAM and the API read. A disagreement here is a policy break, not a test to relax.
 */

const REPO = resolve(__dirname, '../../../..');
const VECTORS = resolve(REPO, 'contracts/company-name-normalization.vectors.json');
const IAM_NORMALIZER = resolve(REPO, 'services/orqentra-iam/src/common/company-name.ts');
const LOCAL = resolve(__dirname, 'name-key.ts');

interface Vector {
  name: string;
  input: string;
  expected: string;
}
const vectors: Vector[] = JSON.parse(readFileSync(VECTORS, 'utf8')).vectors;
const cp = (...points: number[]) => String.fromCodePoint(...points);

describe('entityNameKey — shared company-name vectors', () => {
  it('the shared vector file is present and non-trivial', () => {
    expect(vectors.length).toBeGreaterThan(20);
  });

  it.each(vectors.map((v) => [v.name, v] as const))('%s', (_name, vector) => {
    expect(entityNameKey(vector.input)).toBe(vector.expected);
  });
});

describe('entityNameKey — the IAM normalizer, reused unchanged', () => {
  function body(source: string, name: string, regexName: string): string {
    const regex = new RegExp(`const ${regexName} =\\s*\\n?\\s*(/[^\\n]+/g);`).exec(source)?.[1];
    const fn = new RegExp(`export function ${name}\\(value: string\\): string \\{([\\s\\S]*?)\\n\\}`).exec(source)?.[1];
    expect(regex).toBeDefined();
    expect(fn).toBeDefined();
    return `${regex}|${(fn as string).replace(new RegExp(regexName, 'g'), 'WS')}`;
  }

  it('has byte-identical whitespace set and step sequence to normalizeCompanyName', () => {
    const iam = body(readFileSync(IAM_NORMALIZER, 'utf8'), 'normalizeCompanyName', 'COMPANY_NAME_WHITESPACE');
    const local = body(readFileSync(LOCAL, 'utf8'), 'entityNameKey', 'NAME_KEY_WHITESPACE');
    expect(local).toBe(iam);
  });

  it('never uses a locale-sensitive operation', () => {
    expect(readFileSync(LOCAL, 'utf8')).not.toMatch(/toLocale(Lower|Upper)Case|localeCompare|Intl\./);
  });
});

describe('entityNameKey — what it must NOT strip (distinct entities stay distinct)', () => {
  it.each([
    ['punctuation', 'Acme, Ltd.', 'acme, ltd.'],
    ['legal suffix', 'Acme GmbH', 'acme gmbh'],
    ['digits', 'Pump 7', 'pump 7'],
    ['diacritics', 'M' + cp(0xfc) + 'ller', 'm' + cp(0xfc) + 'ller'],
    ['symbols', 'A&B (Holdings) #2', 'a&b (holdings) #2'],
  ])('preserves %s', (_label, input, expected) => {
    expect(entityNameKey(input)).toBe(expected);
  });

  it('keeps the classic collapse pairs apart', () => {
    expect(entityNameKey('Acme Ltd')).not.toBe(entityNameKey('Acme'));
    expect(entityNameKey('M' + cp(0xfc) + 'ller')).not.toBe(entityNameKey('Muller'));
    expect(entityNameKey('Pump 1')).not.toBe(entityNameKey('Pump 7'));
  });

  it('folds dotted capital I and final sigma deterministically', () => {
    expect(entityNameKey(cp(0x130) + 'stanbul')).toBe('istanbul');
    expect(entityNameKey(cp(0x39f, 0x3a3))).toBe(cp(0x3bf, 0x3c3));
    expect(entityNameKey(cp(0x3bf, 0x3c2))).toBe(cp(0x3bf, 0x3c3));
  });

  it('collapses whitespace runs and trims, and is idempotent', () => {
    expect(entityNameKey('  Acme \t\n Trading  ')).toBe('acme trading');
    const once = entityNameKey(' ' + cp(0xff21) + 'CME' + cp(0x3000) + 'Trading ');
    expect(entityNameKey(once)).toBe(once);
  });
});

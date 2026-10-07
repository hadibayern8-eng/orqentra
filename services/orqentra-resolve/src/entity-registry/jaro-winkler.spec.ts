import { JARO_WINKLER_MAX_PREFIX, JARO_WINKLER_PREFIX_SCALE, jaroWinkler } from './jaro-winkler';

/**
 * S13-3 / D-S13-5 — Jaro-Winkler over Unicode code points, p = 0.1, max prefix 4, no boost threshold.
 */

const cp = (...points: number[]) => String.fromCodePoint(...points);

describe('jaroWinkler — pinned vectors', () => {
  it('pins the frozen parameters', () => {
    expect(JARO_WINKLER_PREFIX_SCALE).toBe(0.1);
    expect(JARO_WINKLER_MAX_PREFIX).toBe(4);
  });

  it.each([
    ['MARTHA', 'MARHTA', 0.9611111111111111],
    ['DWAYNE', 'DUANE', 0.84],
    ['DIXON', 'DICKSONX', 0.8133333333333332],
    ['acme trading', 'acme traders', 0.9],
    ['acme trading', 'acme trading gmbh', 0.9411764705882353],
    ['blue harbor foods', 'green harbor foods', 0.7718643012760661],
  ])('%s ~ %s = %d', (a, b, expected) => {
    expect(jaroWinkler(a, b)).toBeCloseTo(expected, 12);
  });

  it('identical strings score exactly 1 and disjoint strings exactly 0', () => {
    expect(jaroWinkler('acme', 'acme')).toBe(1);
    expect(jaroWinkler('', '')).toBe(1);
    expect(jaroWinkler('abc', 'xyz')).toBe(0);
    expect(jaroWinkler('abc', '')).toBe(0);
  });

  it('caps the common prefix at 4 (a 7-symbol shared prefix scores like a 4-symbol one)', () => {
    // jaro("abcdefgh", "abcdefgx") = (7/8 + 7/8 + 7/7) / 3 = 0.91666…; prefix capped at 4 → j + 0.4 (1 - j) = 0.95.
    const j = (7 / 8 + 7 / 8 + 1) / 3;
    expect(jaroWinkler('abcdefgh', 'abcdefgx')).toBeCloseTo(j + 4 * 0.1 * (1 - j), 12);
    expect(jaroWinkler('abcdefgh', 'abcdefgx')).toBeCloseTo(0.95, 12);
  });

  it('has no boost threshold: a low Jaro score still receives the prefix bonus', () => {
    const j = (2 / 6 + 2 / 6 + 1) / 3; // "ab" matched in "abxxxx" / "abyyyy"
    expect(jaroWinkler('abxxxx', 'abyyyy')).toBeCloseTo(j + 2 * 0.1 * (1 - j), 12);
  });
});

describe('jaroWinkler — Unicode code points, not UTF-16 units', () => {
  it('an astral symbol is ONE symbol', () => {
    const smile = cp(0x1f600);
    expect(jaroWinkler(`a${smile}b`, `a${smile}c`)).toBe(jaroWinkler('axb', 'axc'));
    expect(jaroWinkler(smile + 'bc', smile + 'bc')).toBe(1);
  });

  it('distinct astral symbols sharing a high surrogate do not match', () => {
    // U+1F600 and U+1F601 share the UTF-16 high surrogate; as code points they are simply different.
    expect(jaroWinkler(cp(0x1f600), cp(0x1f601))).toBe(0);
  });
});

describe('jaroWinkler — symmetry and determinism', () => {
  // A fixed-seed generator: the same inputs every run.
  function* strings(seed: number, count: number): Generator<string> {
    let state = seed;
    const next = () => (state = (state * 1103515245 + 12345) % 2147483648);
    const alphabet = ['a', 'b', 'c', 'a', ' ', cp(0x1f600), cp(0xfc)];
    for (let i = 0; i < count; i++) {
      const length = 1 + (next() % 10);
      let s = '';
      for (let k = 0; k < length; k++) s += alphabet[next() % alphabet.length];
      yield s;
    }
  }

  it('is exactly symmetric over 20 000 generated pairs', () => {
    const list = [...strings(20261007, 40000)];
    for (let i = 0; i < list.length; i += 2) {
      expect(jaroWinkler(list[i], list[i + 1])).toBe(jaroWinkler(list[i + 1], list[i]));
    }
  });

  it('is deterministic and bounded in [0, 1]', () => {
    for (const s of strings(7, 500)) {
      const v = jaroWinkler(s, 'acab');
      expect(jaroWinkler(s, 'acab')).toBe(v);
      expect(v).toBeGreaterThanOrEqual(0);
      expect(v).toBeLessThanOrEqual(1);
    }
  });
});

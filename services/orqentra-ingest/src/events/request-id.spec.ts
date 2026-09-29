import { canonicalRequestId, REQUEST_ID_PATTERN } from './request-id';

const UUID_V4 = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;

describe('canonicalRequestId', () => {
  it('pins the exact canonical rule shared with orqentra-api', () => {
    expect(REQUEST_ID_PATTERN.source).toBe('^[A-Za-z0-9._:-]{1,128}$');
    expect(REQUEST_ID_PATTERN.flags).toBe('');
  });

  describe('a canonical value is returned VERBATIM', () => {
    it.each([
      ['an opaque id', 'my-trace-id-123'],
      ['a UUID', '3f1d2c4e-1111-4222-8333-944455556666'],
      ['a prefixed UUID', 'req_3f1d2c4e-1111-4222-8333-944455556666'],
      ['every allowed punctuation', 'a.b_c:d-e'],
      ['a single character', 'x'],
      ['exactly 128 characters', 'a'.repeat(128)],
    ])('%s', (_label, value) => {
      expect(canonicalRequestId(value)).toBe(value);
    });

    it('never lower-cases or case-folds', () => {
      expect(canonicalRequestId('ReQ-ABC-Def')).toBe('ReQ-ABC-Def');
    });

    it('returns the same value on every call — nothing is minted for a valid id', () => {
      const id = 'req-stable-1';
      expect([canonicalRequestId(id), canonicalRequestId(id), canonicalRequestId(id)]).toEqual([id, id, id]);
    });
  });

  describe('anything else is REPLACED by one minted UUID, never rejected', () => {
    it.each<[string, unknown]>([
      ['absent', undefined],
      ['null', null],
      ['empty', ''],
      ['whitespace only', '   '],
      ['surrounding whitespace (never trimmed into validity)', ' req-abc '],
      ['an array of values', ['req-a', 'req-b']],
      ['two headers Node joined with a comma', 'A, B'],
      ['a comma without a space', 'A,B'],
      ['129 characters', 'a'.repeat(129)],
      ['a tab', 'a\tb'],
      ['a trailing newline', 'abc\n'],
      ['non-ASCII', 'café'],
      ['a slash', 'a/b'],
      ['a number', 42],
      ['an object', { id: 'req-a' }],
    ])('%s', (_label, value) => {
      const id = canonicalRequestId(value);
      expect(id).toMatch(UUID_V4);
      expect(id).toMatch(REQUEST_ID_PATTERN);
      expect(id).not.toBe(value);
    });

    it('mints a fresh id per request', () => {
      expect(canonicalRequestId(undefined)).not.toBe(canonicalRequestId(undefined));
    });
  });
});

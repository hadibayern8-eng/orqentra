import { returningCount, returningRows } from '../src/database/returning-rows.js';

/**
 * Regression cover for a defect that reached the codebase and was only caught by the Stage B
 * proof suite running two concurrent logins against real PostgreSQL.
 *
 * TypeORM returns rows for a SELECT or INSERT but `[rows, rowCount]` for an UPDATE or DELETE. A
 * conditional update guarded by `result.length > 0` therefore always reported success, which
 * silently disabled the TOTP replay counter and recovery-code single-use.
 */
describe('returningRows', () => {
  describe('the UPDATE / DELETE shape: [rows, rowCount]', () => {
    it('reports ZERO for an update that matched nothing', () => {
      // The exact value TypeORM hands back when a conditional UPDATE ... RETURNING matches no
      // row. Its length is 2, which is why the naive check could never fail.
      const noMatch: unknown = [[], 0];

      expect(noMatch).toHaveLength(2); // the trap, made explicit
      expect(returningRows(noMatch)).toEqual([]);
      expect(returningCount(noMatch)).toBe(0);
    });

    it('reports the matched rows for an update that applied', () => {
      const matched: unknown = [[{ id: 'a' }], 1];

      expect(returningRows(matched)).toEqual([{ id: 'a' }]);
      expect(returningCount(matched)).toBe(1);
    });

    it('handles a multi-row update', () => {
      const matched: unknown = [[{ id: 'a' }, { id: 'b' }], 2];
      expect(returningCount(matched)).toBe(2);
    });
  });

  describe('the SELECT / INSERT shape: plain rows', () => {
    it('passes rows through unchanged', () => {
      expect(returningRows([{ id: 'a' }])).toEqual([{ id: 'a' }]);
      expect(returningCount([{ id: 'a' }])).toBe(1);
    });

    it('treats an empty result as zero rows', () => {
      expect(returningCount([])).toBe(0);
    });

    it('does not mistake two returned rows for the tuple shape', () => {
      // Two row OBJECTS, not [array, number] — the discriminator is the element types, so a
      // two-row SELECT is never misread as an affected-row tuple.
      const twoRows: unknown = [{ id: 'a' }, { id: 'b' }];
      expect(returningCount(twoRows)).toBe(2);
    });

    it('does not mistake a two-row result whose second value is numeric', () => {
      const twoRows: unknown = [{ count: 1 }, { count: 2 }];
      expect(returningCount(twoRows)).toBe(2);
    });
  });

  describe('defensive input', () => {
    it.each([
      ['null', null],
      ['undefined', undefined],
      ['an object', { rows: [] }],
      ['a number', 0],
    ])('treats %s as zero rows rather than throwing', (_label, value) => {
      expect(returningCount(value)).toBe(0);
    });
  });
});

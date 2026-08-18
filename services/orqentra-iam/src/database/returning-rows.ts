/**
 * Normalises what TypeORM's raw `query()` returns, so `RETURNING` rows can be counted safely.
 *
 * <h3>The trap this exists to close</h3>
 * <p>
 * TypeORM's PostgreSQL driver shapes the result differently depending on the statement. For a
 * SELECT or an INSERT it returns the rows. For an UPDATE or a DELETE it returns
 * {@code [rows, rowCount]} — a two-element tuple, ALWAYS, whether the statement matched a
 * thousand rows or none at all.
 * </p>
 *
 * <p>
 * The consequence is quiet and severe. The natural way to test whether a conditional update
 * applied is:
 * </p>
 *
 * <pre>
 *   const updated = await manager.query(`UPDATE ... WHERE ... RETURNING id`);
 *   if (Array.isArray(updated) &amp;&amp; updated.length &gt; 0) { ... }   // ALWAYS TRUE
 * </pre>
 *
 * <p>
 * That guard can never fail, because the tuple's length is 2 regardless. Any invariant expressed
 * as "the UPDATE either applied or it did not" — a monotonic replay counter, a single-use
 * credential, an optimistic-concurrency check — silently becomes "the UPDATE always applied".
 * The code reads correctly, the unit tests pass against a mock that returns whatever the author
 * expected, and the defect only appears under real concurrency against a real database.
 * </p>
 *
 * <p>
 * This was found exactly that way: the Stage B proof suite ran two concurrent logins presenting
 * the same TOTP code and both succeeded, because {@code commitFactorUse} could not tell that its
 * update had matched nothing.
 * </p>
 *
 * <h3>Why a helper rather than reshaping every query</h3>
 * <p>
 * Rewriting each statement as {@code WITH updated AS (UPDATE ... RETURNING id) SELECT * FROM
 * updated} also works, because the driver then sees a SELECT. But it hides the reason in SQL
 * that looks gratuitously complicated, and the next person to write a plain UPDATE reintroduces
 * the bug. One named function that every mutating-with-RETURNING call goes through keeps the
 * hazard in one place, with this explanation attached to it.
 * </p>
 */
export function returningRows<T = Record<string, unknown>>(result: unknown): T[] {
  if (!Array.isArray(result)) return [];

  // The UPDATE/DELETE shape: exactly [rows, rowCount]. A plain rows array cannot look like this,
  // because node-postgres yields row OBJECTS, never nested arrays, in its first position.
  if (
    result.length === 2 &&
    Array.isArray(result[0]) &&
    typeof result[1] === 'number'
  ) {
    return result[0] as T[];
  }

  return result as T[];
}

/** How many rows a mutating statement actually affected. */
export function returningCount(result: unknown): number {
  return returningRows(result).length;
}

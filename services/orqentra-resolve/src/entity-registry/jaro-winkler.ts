/**
 * BUILD ORDER STEP 13, S13-3 — JARO-WINKLER, THE FINAL SIMILARITY (D-S13-5). NOT MOUNTED.
 *
 * The standard definition over Unicode CODE POINTS (never UTF-16 code units, so an astral character is one symbol),
 * prefix scale p = 0.1, maximum common prefix 4, and NO boost threshold. The result is a double in [0, 1], compared
 * UNROUNDED by the classifier.
 *
 * pg_trgm only retrieves and bounds candidates; its similarity() is never this score. No fuzzy-matching library, no
 * Levenshtein. Any change here is a matching-policy change (MATCHING_POLICY_VERSION).
 */
export const JARO_WINKLER_PREFIX_SCALE = 0.1;
export const JARO_WINKLER_MAX_PREFIX = 4;

function codePoints(value: string): number[] {
  const out: number[] = [];
  for (const symbol of value) out.push(symbol.codePointAt(0) as number);
  return out;
}

/** The Jaro similarity of two code-point sequences. Two empty sequences are identical (1). */
function jaro(a: readonly number[], b: readonly number[]): number {
  if (a.length === 0 && b.length === 0) return 1;
  if (a.length === 0 || b.length === 0) return 0;

  const window = Math.max(0, Math.floor(Math.max(a.length, b.length) / 2) - 1);
  const aMatched = new Array<boolean>(a.length).fill(false);
  const bMatched = new Array<boolean>(b.length).fill(false);

  let matches = 0;
  for (let i = 0; i < a.length; i++) {
    const from = Math.max(0, i - window);
    const to = Math.min(b.length - 1, i + window);
    for (let j = from; j <= to; j++) {
      if (bMatched[j] || a[i] !== b[j]) continue;
      aMatched[i] = true;
      bMatched[j] = true;
      matches++;
      break;
    }
  }
  if (matches === 0) return 0;

  // Half the number of matched symbols that appear in a different order.
  let outOfOrder = 0;
  let k = 0;
  for (let i = 0; i < a.length; i++) {
    if (!aMatched[i]) continue;
    while (!bMatched[k]) k++;
    if (a[i] !== b[k]) outOfOrder++;
    k++;
  }
  const transpositions = outOfOrder / 2;

  return (matches / a.length + matches / b.length + (matches - transpositions) / matches) / 3;
}

export function jaroWinkler(left: string, right: string): number {
  const a = codePoints(left);
  const b = codePoints(right);
  const j = jaro(a, b);

  let prefix = 0;
  const limit = Math.min(JARO_WINKLER_MAX_PREFIX, a.length, b.length);
  while (prefix < limit && a[prefix] === b[prefix]) prefix++;

  return j + prefix * JARO_WINKLER_PREFIX_SCALE * (1 - j);
}

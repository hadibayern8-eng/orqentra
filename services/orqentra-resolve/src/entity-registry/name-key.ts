/**
 * BUILD ORDER STEP 13, S13-3 — THE ENTITY NAME KEY (D-S13-5). NOT MOUNTED.
 *
 * The existing company-name normalizer, REUSED UNCHANGED as a service-local copy of
 * `services/orqentra-iam/src/common/company-name.ts` → `normalizeCompanyName`, pinned by the SAME shared vectors
 * (`contracts/company-name-normalization.vectors.json`, read by name-key.spec.ts). No new contract file.
 *
 * NFKC → fold İ → collapse the explicit whitespace set to one ASCII space → trim → locale-INVARIANT toLowerCase()
 * → fold ς to σ.
 *
 * It deliberately strips NOTHING ELSE: no punctuation, legal suffixes, diacritics or digits. Stripping them would
 * collapse distinct entities ("Acme Ltd" / "Acme", "Müller" / "Muller", "Pump 1" / "Pump 7").
 *
 * The key is computed HERE, in TypeScript, and stored as `entity_canonical.name_key`. It is never recomputed in SQL
 * (SQL lower() follows the database collation). The raw subject name stays the canonical display `name`; the S13-1
 * carrier is never mutated.
 *
 * Any change to this function is a matching-policy change and must increment MATCHING_POLICY_VERSION.
 */

/** Exactly JavaScript's `\s`, spelled out (see company-name.ts for why the set is explicit). */
const NAME_KEY_WHITESPACE = /[\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff]+/g;

export function entityNameKey(value: string): string {
  return value
    .normalize('NFKC')
    .replace(/\u0130/g, 'i')
    .replace(NAME_KEY_WHITESPACE, ' ')
    .trim()
    .toLowerCase()
    .replace(/\u03c2/g, '\u03c3');
}

/**
 * THE canonical company-name normalizer.
 *
 * Login asks for a Company Name rather than a tenant UUID, so a human-typed string has to be
 * compared against `organizations.name`. That comparison needs one deterministic definition, in one
 * place — two normalizers that disagree by a single rule would mean a company that can be logged
 * into through one code path and not another.
 *
 * WHAT IS DELIBERATELY NOT DONE, AND WHY
 *
 * Nothing here strips punctuation, legal suffixes (Ltd, GmbH, LLC), diacritics or symbols. Each of
 * those would COLLAPSE genuinely different companies onto the same key — "Müller" and "Muller",
 * "Acme Ltd" and "Acme" — and in a multi-tenant system a collapse is not a convenience, it is two
 * distinct tenants becoming ambiguous. Ambiguity fails login closed (see the resolver), so an
 * over-eager rule here would lock real customers out while making the name space smaller and
 * easier to guess. Conservative normalization is the safe direction.
 *
 * Casing uses String.prototype.toLowerCase(), which is locale-INVARIANT. toLocaleLowerCase() is
 * deliberately not used: under a Turkish locale it maps 'I' to 'ı', so the same input would
 * normalize differently depending on where the server happens to run.
 *
 * `organizations.name` keeps whatever the operator authored — this value is a lookup key only and
 * is never displayed or stored.
 */

/** Upper bound on accepted input. Not a security control; it stops absurd payloads early. */
export const COMPANY_NAME_MAX_LENGTH = 200;

/**
 * The whitespace set, written out rather than left to `\s`.
 *
 * This is exactly what JavaScript's `\s` matches. It is spelled out because the C# half of this
 * rule cannot say `\s`: .NET's char.IsWhiteSpace covers U+0085 (which `\s` does not) and omits
 * U+FEFF (which `\s` does match). Relying on each runtime's own idea of "whitespace" would put a
 * two-character disagreement at the centre of tenant resolution.
 */
const COMPANY_NAME_WHITESPACE =
  /[\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff]+/g;

/**
 * NFKC → fold İ → collapse whitespace runs to one ASCII space → trim → lowercase → fold ς.
 *
 * NFKC first so compatibility forms (full-width "Ａ", ligatures, non-breaking spaces) reduce to
 * their canonical equivalents before anything else looks at them.
 *
 * THE TWO EXPLICIT LETTER FOLDS EXIST TO MAKE THE RUNTIMES AGREE
 *
 * Unicode lowercasing is not one operation. JavaScript's toLowerCase() applies FULL case mapping;
 * .NET's ToLowerInvariant() applies SIMPLE case mapping. They differ in exactly two ways that can
 * reach this function, and one of them is dangerous:
 *
 *   ς — JavaScript applies the Final_Sigma rule, so "ΟΣ" lowercases to "ος" with a final sigma,
 *       while .NET produces "οσ". That is the unsafe direction: IAM would judge two names
 *       identical (ambiguous, so BOTH tenants fail login) while the rename collision check judged
 *       them distinct and allowed the rename that created the ambiguity. Folding ς to σ on both
 *       sides removes the disagreement, and treating a final sigma as the same letter as a medial
 *       one is correct for a lookup key regardless.
 *
 *   İ — U+0130 lowercases to "i" plus a combining dot above under full mapping, and to a bare "i"
 *       under simple mapping. Mapping it to "i" before the fold makes both runtimes agree.
 *
 * Both folds are applied identically in Organizations/CompanyName.cs, and the parity vectors in
 * contracts/company-name-normalization.vectors.json pin them from both sides.
 */
export function normalizeCompanyName(value: string): string {
  return value
    .normalize('NFKC')
    .replace(/\u0130/g, 'i')
    .replace(COMPANY_NAME_WHITESPACE, ' ')
    .trim()
    .toLowerCase()
    .replace(/\u03c2/g, '\u03c3');
}

/**
 * The SQL expression that reproduces normalizeCompanyName() inside PostgreSQL, used only to narrow
 * candidates before the authoritative comparison happens in TypeScript.
 *
 * It is a PRE-FILTER, never the decision. PostgreSQL's lower() honours the database collation
 * (en_US.utf8 here) while JavaScript's toLowerCase() is locale-invariant, so for exotic scripts the
 * two could in principle disagree. Keeping TypeScript authoritative means any such divergence can
 * only drop a candidate — a failed login, which is safe — and can never admit one the canonical
 * normalizer would have rejected.
 *
 * Collapse BEFORE btrim, which is the opposite of the order the TypeScript reads in. PostgreSQL's
 * btrim() with no character argument strips spaces and nothing else, so trimming first would leave
 * a leading tab in place for the collapse to turn into a leading space — and that surviving space
 * would make the key differ from the TypeScript one for the whole of that organization's lifetime.
 * Collapsing first turns every whitespace run into a plain space, which btrim then does remove.
 */
export function companyNameSqlNormalized(column: string): string {
  return `lower(btrim(regexp_replace(normalize(${column}, NFKC), '\\s+', ' ', 'g')))`;
}

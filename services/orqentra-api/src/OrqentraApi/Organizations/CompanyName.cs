using System.Globalization;
using System.Text;

namespace OrqentraApi.Organizations;

/// <summary>
/// Canonical company-name normalization — the .NET half of a rule that MUST agree, character for
/// character, with services/orqentra-iam/src/common/company-name.ts.
///
/// WHY TWO IMPLEMENTATIONS OF ONE RULE EXIST
///   IAM resolves a login by company name; this service is the only thing that can change a company
///   name. Both sides therefore decide what "the same name" means, in different languages. If they
///   ever disagree, a rename this service considers unique could produce two organizations IAM
///   considers identical — and IAM refuses ambiguity, so the disagreement would surface as a tenant
///   locked out of its own product. Parity is pinned from both sides by the shared vectors in
///   contracts/company-name-normalization.vectors.json.
///
/// THE RULE
///   NFKC, fold U+0130, collapse whitespace runs to one ASCII space, trim, lowercase, fold final
///   sigma.
///
/// Nothing strips punctuation, diacritics or legal suffixes. Those would collapse genuinely
/// distinct companies onto one key, and in this system a collapse is not a convenience — it makes
/// two tenants ambiguous, which locks both out.
/// </summary>
public static class CompanyName
{
    /// <summary>Upper bound accepted by the update API. Ergonomic, not a security control.</summary>
    public const int MaxLength = 200;

    private const char DottedCapitalI = (char)0x0130;
    private const char FinalSigma     = (char)0x03C2;
    private const char MedialSigma    = (char)0x03C3;

    /// <summary>
    /// Exactly the set JavaScript's \s matches, written out as code points rather than delegated
    /// to char.IsWhiteSpace.
    ///
    /// .NET and JavaScript disagree about whitespace in two places: char.IsWhiteSpace accepts
    /// U+0085 (NEL), which \s does not, and rejects U+FEFF, which \s accepts. Using each runtime's
    /// built-in predicate would put that two-character disagreement directly underneath tenant
    /// resolution.
    /// </summary>
    private static bool IsCompanyNameWhitespace(char ch) =>
        ch == 0x0009 || ch == 0x000A || ch == 0x000B || ch == 0x000C || ch == 0x000D
        || ch == 0x0020 || ch == 0x00A0 || ch == 0x1680
        || (ch >= 0x2000 && ch <= 0x200A)
        || ch == 0x2028 || ch == 0x2029 || ch == 0x202F || ch == 0x205F
        || ch == 0x3000 || ch == 0xFEFF;

    public static string Normalize(string value)
    {
        // NFKC first, so compatibility forms (full-width letters, ligatures, non-breaking spaces)
        // reduce before anything else inspects the string.
        var nfkc = value.Normalize(NormalizationForm.FormKC);

        var sb = new StringBuilder(nfkc.Length);
        var pendingSpace = false;
        foreach (var ch in nfkc)
        {
            if (IsCompanyNameWhitespace(ch))
            {
                // Collapse runs, and drop leading whitespace by only emitting once something else has.
                if (sb.Length > 0) pendingSpace = true;
                continue;
            }
            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }

            // U+0130 lowercases to "i" plus a combining dot above under JavaScript's FULL case
            // mapping, and to a bare "i" under .NET's SIMPLE mapping. Folding it here, before the
            // case fold, makes both runtimes produce the same key.
            sb.Append(ch == DottedCapitalI ? 'i' : ch);
        }
        // A trailing run leaves pendingSpace set and is simply never emitted - that is the trim.

        // ToLowerInvariant, never ToLower(): a Turkish culture maps 'I' to a dotless lowercase i,
        // so a culture-aware fold would make the key depend on where the server happens to run.
        var lowered = sb.ToString().ToLowerInvariant();

        // Final sigma. JavaScript applies the Final_Sigma context rule, so a word ending in a Greek
        // capital sigma lowercases to a FINAL sigma there and a medial one here. That is the
        // dangerous direction: IAM would judge two names identical (ambiguous, so both tenants fail
        // login) while this service judged them distinct and allowed the rename that created the
        // ambiguity. Folding the two sigma forms together on both sides removes the disagreement.
        return lowered.Replace(FinalSigma, MedialSigma);
    }
}

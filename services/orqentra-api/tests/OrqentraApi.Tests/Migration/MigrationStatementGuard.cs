using System.Text.RegularExpressions;

namespace OrqentraApi.Tests.Migration;

/// <summary>
/// A FAIL-CLOSED STATEMENT ALLOWLIST FOR ONE MIGRATION. NOT A POSTGRESQL PARSER, AND IT MUST NEVER BE
/// DESCRIBED AS ONE.
///
/// Two weaker designs were tried on the way here and both were vacuous:
///
///   1. SUBSTRING SCANNING. The existing V035-V037 guard asserts the uppercased text does not CONTAIN
///      "UPDATE"/"DELETE". That works only because those migrations happen to contain neither word.
///      Against a migration with an updated_at column or an ON DELETE NO ACTION clause it produces
///      false positives, and the obvious "fix" — deleting the check — produces a false negative.
///
///   2. STATEMENT-INITIAL VERB MATCHING. Better, but still a denylist: a data modification can begin
///      with WITH and mutate later in the same statement, so `WITH x AS (...) UPDATE ...` sails past a
///      scanner that only looks at the first word for known DML verbs.
///
/// A denylist has to enumerate every way to write a mutation. An ALLOWLIST has to enumerate the small,
/// known set of statement forms one reviewed migration actually uses, and rejects everything else —
/// including forms nobody thought of. That is the only version of this idea that fails closed.
///
/// Scope is deliberately narrow: it is applied to V038, whose complete legitimate statement vocabulary
/// is a handful of forms. It makes no claim about arbitrary SQL.
/// </summary>
public static class MigrationStatementGuard
{
    /// <summary>
    /// The complete set of top-level statement forms V038 uses. Adding one here is a review decision,
    /// not a convenience: each entry widens what any guarded migration may do.
    /// </summary>
    public static readonly IReadOnlyList<string> AllowedStatementPrefixes =
    [
        "SET LOCAL",
        "CREATE TABLE",
        "CREATE INDEX",
        // The tenant-safe composite foreign-key target on connectors: a standalone non-partial unique
        // index, which PostgreSQL accepts as a foreign-key target exactly as it accepts a constraint.
        "CREATE UNIQUE INDEX",
        "ALTER TABLE",
        "CREATE POLICY",
        "COMMENT ON",
    ];

    /// <summary>
    /// Refused ANYWHERE inside an otherwise allowed statement, because a prefix match alone cannot see
    /// them: "CREATE TABLE IF NOT EXISTS" begins with "CREATE TABLE", and "ALTER TABLE t DROP
    /// CONSTRAINT c" begins with "ALTER TABLE".
    ///
    /// A versioned migration runs exactly once against an expected schema and must fail loudly on
    /// anything unexpected. IF NOT EXISTS compares names only, so it silently accepts a same-named
    /// object with a different definition; IF EXISTS exists only to make a drop survive a replay; and a
    /// migration that only adds new objects has nothing legitimate to DROP.
    /// </summary>
    public static readonly IReadOnlyList<(string Pattern, string Reason)> ForbiddenWithinStatement =
    [
        (@"\bIF\s+NOT\s+EXISTS\b",
            "IF NOT EXISTS silently accepts a pre-existing object of the same name whatever its " +
            "definition; a versioned migration must fail loudly on schema drift instead"),
        (@"\bIF\s+EXISTS\b",
            "IF EXISTS is a replay idiom; a versioned migration runs once against an expected schema"),
        (@"\bDROP\b",
            "DROP of any kind is refused; this migration is purely additive"),
    ];

    /// <summary>One rejected statement: what it was, and the prefix that made it unrecognised.</summary>
    public sealed record Violation(string Statement, string Reason)
    {
        /// <summary>The first few words, which is what identifies the form without dumping the SQL.</summary>
        public string Excerpt => Statement.Length <= 80 ? Statement : Statement[..80] + "...";

        public override string ToString() => $"{Reason}: {Excerpt}";
    }

    /// <summary>
    /// Splits <paramref name="sql"/> into top-level statements and returns every one whose form is not
    /// on the allowlist. An empty result means the migration is purely the approved DDL.
    /// </summary>
    public static IReadOnlyList<Violation> Inspect(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);

        var stripped = StripCommentsAndLiterals(sql);

        // Dollar quoting would let an arbitrary body — a DO block, a function, anything — hide from the
        // splitter below, because $$...$$ is not a single-quoted literal and may contain semicolons.
        // Rather than grow a second stripper for it, the guard refuses any migration that contains the
        // character at all. V038 needs none: it has no DO block and defines no function.
        if (stripped.Contains('$', StringComparison.Ordinal))
        {
            return
            [
                new Violation(
                    "<dollar-quoted section>",
                    "the migration contains a dollar-quote character, which this guard refuses to " +
                    "reason about because a dollar-quoted body can hide any statement from the splitter")
            ];
        }

        var violations = new List<Violation>();

        foreach (var statement in stripped.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            // Collapse all whitespace so a prefix spanning a newline still matches its allowlist entry.
            var normalized = Regex.Replace(statement, @"\s+", " ").Trim();
            if (normalized.Length == 0) continue;

            var matched = AllowedStatementPrefixes.Any(prefix =>
                normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

            if (!matched)
            {
                violations.Add(new Violation(
                    normalized,
                    "top-level statement form is not on the approved allowlist"));
                continue;
            }

            foreach (var (pattern, reason) in ForbiddenWithinStatement)
            {
                if (Regex.IsMatch(normalized, pattern, RegexOptions.IgnoreCase))
                    violations.Add(new Violation(normalized, reason));
            }
        }

        return violations;
    }

    /// <summary>
    /// Removes block comments, line comments and single-quoted string literals, in that order.
    ///
    /// Literals go last and are replaced by an empty literal rather than deleted, so that a CHECK such
    /// as a regular expression keeps its syntactic place while its CONTENTS — which legitimately
    /// contain semicolons, dollar signs and SQL keywords as data — stop being scanned as SQL.
    /// </summary>
    private static string StripCommentsAndLiterals(string sql)
    {
        var text = Regex.Replace(sql, @"/\*.*?\*/", " ", RegexOptions.Singleline);
        text = Regex.Replace(text, @"--[^\r\n]*", " ");
        text = Regex.Replace(text, @"'(?:[^']|'')*'", "''", RegexOptions.Singleline);
        return text;
    }
}

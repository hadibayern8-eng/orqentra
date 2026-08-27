using System.Globalization;

namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>How a strong revision entity tag was interpreted.</summary>
public enum RevisionPreconditionParse
{
    /// <summary>Exactly one strong entity tag carrying the expected format prefix.</summary>
    Valid,

    /// <summary>Header absent or empty — 428, never treated as "act on whatever is current".</summary>
    Missing,

    /// <summary>Present but not a single well-formed strong tag of the expected namespace — 400.</summary>
    Malformed,
}

public readonly record struct RevisionPreconditionResult(
    RevisionPreconditionParse Parse, long ExpectedRevision)
{
    public static readonly RevisionPreconditionResult Missing =
        new(RevisionPreconditionParse.Missing, 0);

    public static readonly RevisionPreconditionResult Malformed =
        new(RevisionPreconditionParse.Malformed, 0);

    public static RevisionPreconditionResult Valid(long revision)
        => new(RevisionPreconditionParse.Valid, revision);
}

/// <summary>
/// Strict strong-entity-tag machinery shared by the connector concurrency surfaces, parameterised by
/// an EXPLICIT format prefix.
///
/// THE PREFIX IS THE POINT, NOT AN IMPLEMENTATION DETAIL
///
/// Two different resources on the same connector are both validated by the configuration epoch: the
/// operator RECOVERY resource (<c>"1:11"</c>) and the CONFIGURATION resource (<c>"cfg-1:11"</c>).
/// The number in them is the same number, which is exactly why the namespaces must not be
/// interchangeable — an operator holding a recovery ETag must not be able to spend it on a
/// configuration write, and vice versa. Parsing is therefore always told which namespace it is
/// reading, and a tag from the other one is MALFORMED, not merely mismatched.
///
/// The strictness below is deliberate; each tolerance would weaken the guarantee the header exists
/// to provide:
///
///   "*"                   a wildcard means "whatever is current" — the precise semantics that make
///                         a stale request dangerous
///   W/"cfg-1:11"          a weak validator asserts semantic equivalence, not identity
///   "cfg-1:11","cfg-1:12" a list would force the server to pick, and picking is guessing
///   "cfg-2:11"            an unknown format version, whose meaning is not established
///   "1:11"                the RECOVERY namespace, presented to configuration
///   cfg-1:11              unquoted — not an entity tag at all
///   "cfg-1:-1" / "cfg-1:1x"  not a valid epoch
/// </summary>
public static class ConnectorRevisionETag
{
    /// <summary>Renders the strong entity tag, quotes included, for an <c>ETag</c> header.</summary>
    public static string Format(string prefix, long revision)
        => $"\"{prefix}:{revision.ToString(CultureInfo.InvariantCulture)}\"";

    /// <summary>Parses an <c>If-Match</c> header value in the named namespace, and no other.</summary>
    public static RevisionPreconditionResult Parse(string? headerValue, string expectedPrefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedPrefix);

        if (string.IsNullOrWhiteSpace(headerValue)) return RevisionPreconditionResult.Missing;

        var value = headerValue.Trim();

        // A list of tags, or any trailing token, is ambiguous. Never silently take the first.
        if (value.Contains(',')) return RevisionPreconditionResult.Malformed;

        // Wildcard and weak validators are refused explicitly so the reason is unmistakable.
        if (value == "*") return RevisionPreconditionResult.Malformed;
        if (value.StartsWith("W/", StringComparison.Ordinal)) return RevisionPreconditionResult.Malformed;

        if (value.Length < 2 || value[0] != '"' || value[^1] != '"')
            return RevisionPreconditionResult.Malformed;

        var inner = value[1..^1];
        if (inner.Contains('"')) return RevisionPreconditionResult.Malformed;

        // LAST colon, not first: the prefix may itself contain no colon, but reading from the right
        // means "cfg-1:11" splits at the separator regardless of how the prefix is spelled.
        var separator = inner.LastIndexOf(':');
        if (separator <= 0 || separator == inner.Length - 1) return RevisionPreconditionResult.Malformed;

        if (!string.Equals(inner[..separator], expectedPrefix, StringComparison.Ordinal))
            return RevisionPreconditionResult.Malformed;

        var revisionText = inner[(separator + 1)..];

        // NumberStyles.None: no sign, no whitespace, no thousands separators. "+11", " 11" and
        // "-1" are all rejected, and an epoch is non-negative by V035's CHECK constraint.
        if (!long.TryParse(revisionText, NumberStyles.None, CultureInfo.InvariantCulture, out var revision))
            return RevisionPreconditionResult.Malformed;

        return revision < 0
            ? RevisionPreconditionResult.Malformed
            : RevisionPreconditionResult.Valid(revision);
    }
}

/// <summary>
/// The concurrency token for the generic CONFIGURATION resource.
///
/// WHY THE CONFIGURATION EPOCH IS A SOUND ETAG
///
/// Every write that changes a connector's desired configuration advances
/// <c>configuration_revision</c> in the SAME statement that applies it, and the epoch never
/// decreases. So a client holding the epoch it observed is addressing exactly the state it read.
///
/// <c>cfg-1:0</c> IS A REAL, ISSUABLE TAG. An unadopted connector sits at epoch 0, and the first
/// write must present it — that is what makes creation a compare-and-set like every other write,
/// rather than a special case where two callers can both "create" the configuration.
///
/// WHAT IT MUST NOT CARRY: nothing beyond the epoch. The pending operation id and the Vault base
/// version are fencing coordinates; an ETag is client-visible and neither belongs in it. Neither is
/// needed either, since the epoch alone discriminates.
/// </summary>
public static class ConnectorConfigurationETag
{
    /// <summary>
    /// The namespace. Distinct from the recovery surface's bare <c>"1"</c> so the two can never be
    /// spent on one another — see <see cref="ConnectorRevisionETag"/>.
    /// </summary>
    public const string Prefix = "cfg-1";

    public static string Format(long configurationRevision)
        => ConnectorRevisionETag.Format(Prefix, configurationRevision);

    public static RevisionPreconditionResult Parse(string? headerValue)
        => ConnectorRevisionETag.Parse(headerValue, Prefix);
}

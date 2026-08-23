using System.Globalization;

namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>How an <c>If-Match</c> header was interpreted.</summary>
public enum RecoveryPreconditionParse
{
    /// <summary>Exactly one strong entity tag in the accepted format.</summary>
    Valid,

    /// <summary>Header absent or empty — 428, never treated as "recover whatever is current".</summary>
    Missing,

    /// <summary>Present but not a single well-formed strong tag of the known version — 400.</summary>
    Malformed,
}

public readonly record struct RecoveryPreconditionResult(
    RecoveryPreconditionParse Parse, long ExpectedRevision)
{
    public static readonly RecoveryPreconditionResult Missing = new(RecoveryPreconditionParse.Missing, 0);
    public static readonly RecoveryPreconditionResult Malformed = new(RecoveryPreconditionParse.Malformed, 0);
    public static RecoveryPreconditionResult Valid(long revision) => new(RecoveryPreconditionParse.Valid, revision);
}

/// <summary>
/// The concurrency token for the operator recovery resource.
///
/// WHY THE CONFIGURATION EPOCH IS A SOUND ETAG
///
/// Opening a secret mutation advances <c>configuration_revision</c> in the SAME statement that
/// claims the pending marker, and that is the only statement in the system which claims one. The
/// epoch never decreases. So a distinct mutation necessarily means a distinct epoch, and an
/// operator holding the epoch they observed cannot address any other mutation.
///
/// WHAT IT MUST NOT CARRY
///
/// The pending operation id and the Vault base version are fencing coordinates. An ETag is
/// client-visible, so neither belongs in it — and neither is needed, since the epoch alone
/// discriminates. Everything the fence actually uses is read from server-owned state.
///
/// The format version prefix exists so a future scheme can be REJECTED rather than silently
/// reinterpreted: an old client's "1:11" must never be read as something else's version 11.
/// </summary>
public static class ConnectorRecoveryETag
{
    private const string FormatVersion = "1";

    /// <summary>Renders the strong entity tag, quotes included, for an <c>ETag</c> header.</summary>
    public static string Format(long configurationRevision)
        => $"\"{FormatVersion}:{configurationRevision.ToString(CultureInfo.InvariantCulture)}\"";

    /// <summary>
    /// Parses an <c>If-Match</c> header value.
    ///
    /// STRICT BY DESIGN. Everything below is rejected rather than accommodated, because each
    /// tolerance would weaken the guarantee the header exists to provide:
    ///
    ///   "*"                  a wildcard means "whatever is current" — the exact semantics that
    ///                        makes a stale operator request dangerous
    ///   W/"1:11"             a weak validator asserts semantic equivalence, not identity; recovery
    ///                        needs identity
    ///   "1:11", "1:12"       a list would force the server to pick, and picking is guessing
    ///   "2:11"               an unknown format version, whose meaning is not established
    ///   1:11                 unquoted — not an entity tag at all
    ///   "1:-1" / "1:1x"      not a valid epoch
    /// </summary>
    public static RecoveryPreconditionResult Parse(string? headerValue)
    {
        if (string.IsNullOrWhiteSpace(headerValue)) return RecoveryPreconditionResult.Missing;

        var value = headerValue.Trim();

        // A list of tags, or any trailing token, is ambiguous. Never silently take the first.
        if (value.Contains(',')) return RecoveryPreconditionResult.Malformed;

        // Wildcard and weak validators are refused explicitly so the reason is unmistakable.
        if (value == "*") return RecoveryPreconditionResult.Malformed;
        if (value.StartsWith("W/", StringComparison.Ordinal)) return RecoveryPreconditionResult.Malformed;

        if (value.Length < 2 ||
            value[0] != '"' || value[^1] != '"')
            return RecoveryPreconditionResult.Malformed;

        var inner = value[1..^1];
        if (inner.Contains('"')) return RecoveryPreconditionResult.Malformed;

        var separator = inner.IndexOf(':');
        if (separator <= 0 || separator == inner.Length - 1) return RecoveryPreconditionResult.Malformed;

        if (!string.Equals(inner[..separator], FormatVersion, StringComparison.Ordinal))
            return RecoveryPreconditionResult.Malformed;

        var revisionText = inner[(separator + 1)..];

        // NumberStyles.None: no sign, no whitespace, no thousands separators. "+11", " 11" and
        // "-1" are all rejected, and an epoch is non-negative by V035's CHECK constraint.
        if (!long.TryParse(revisionText, NumberStyles.None, CultureInfo.InvariantCulture, out var revision))
            return RecoveryPreconditionResult.Malformed;

        return revision < 0
            ? RecoveryPreconditionResult.Malformed
            : RecoveryPreconditionResult.Valid(revision);
    }
}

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
        => ConnectorRevisionETag.Format(FormatVersion, configurationRevision);

    /// <summary>
    /// Parses an <c>If-Match</c> header value in the RECOVERY namespace, and no other.
    ///
    /// The strict rules live in <see cref="ConnectorRevisionETag"/> and are shared with the
    /// configuration surface — one implementation, told which namespace it is reading. What is NOT
    /// shared is the namespace itself: a configuration tag (<c>"cfg-1:11"</c>) presented here is
    /// MALFORMED, because a client holding one has not observed this resource.
    /// </summary>
    public static RecoveryPreconditionResult Parse(string? headerValue)
    {
        var parsed = ConnectorRevisionETag.Parse(headerValue, FormatVersion);

        return parsed.Parse switch
        {
            RevisionPreconditionParse.Missing => RecoveryPreconditionResult.Missing,
            RevisionPreconditionParse.Valid => RecoveryPreconditionResult.Valid(parsed.ExpectedRevision),
            _ => RecoveryPreconditionResult.Malformed,
        };
    }
}

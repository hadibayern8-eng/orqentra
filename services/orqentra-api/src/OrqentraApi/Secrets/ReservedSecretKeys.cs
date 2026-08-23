namespace OrqentraApi.Secrets;

/// <summary>
/// The namespace Orqentra reserves inside a connector's Vault secret document for its own
/// coordination metadata.
///
/// WHY COORDINATION METADATA LIVES BESIDE THE SECRETS AT ALL
///
/// Recovery has to answer "did mutation X land?" after a crash, and the only answer it can trust is
/// one Vault wrote ATOMICALLY with the secret changes themselves. KV v2 custom_metadata is a
/// separate write, so a crash between the two would leave the token and the secrets disagreeing —
/// which is the exact failure being solved. Writing the token in the same merge-patch removes that
/// gap entirely.
///
/// The cost is that Orqentra keys share a document with credentials, so they must be rigorously
/// walled off: providers cannot declare them, callers cannot address them, and the ordinary secret
/// APIs neither return nor accept them.
/// </summary>
public static class ReservedSecretKeys
{
    /// <summary>
    /// Prefix owned by Orqentra. Double underscore because no current or plausible provider field
    /// uses one — today's Odoo keys are <c>url</c>, <c>database</c>, <c>username</c>,
    /// <c>api_key</c>, <c>api_mode</c>, <c>timezone</c>, <c>date_format</c>.
    /// </summary>
    public const string Prefix = "__orqentra_";

    /// <summary>
    /// The single coordination key. Its value identifies the last operation to write this document:
    ///
    ///   <c>mutation:{operationId}</c>   a secret mutation applied
    ///   <c>fence:{operationId}</c>      recovery fenced that mutation out
    ///
    /// Both are DERIVED FROM THE OPERATION ID ALREADY IN POSTGRESQL, so recovery can recognise
    /// either without a second stored column. No secret value is ever encoded here.
    /// </summary>
    public const string CoordinationKey = Prefix + "mutation";

    /// <summary>Ordinal, case-sensitive — the same matching rule connector field keys use.</summary>
    public static bool IsReserved(string? key)
        => key is not null && key.StartsWith(Prefix, StringComparison.Ordinal);

    public static string MutationToken(Guid operationId) => $"mutation:{operationId}";

    /// <summary>
    /// The fence token for a mutation, derived deterministically from that mutation's own id.
    ///
    /// Deterministic on purpose: recovery can recompute it from PostgreSQL state alone, so a fence
    /// whose response was lost is still recognisable on the next attempt — and no extra column is
    /// needed to remember it.
    /// </summary>
    public static string FenceToken(Guid operationId) => $"fence:{operationId}";

    /// <summary>Guard for the ordinary secret APIs, which must never touch this namespace.</summary>
    public static void RejectIfReserved(string key, string parameterName)
    {
        if (IsReserved(key))
            throw new ArgumentException(
                $"'{key}' is in the reserved '{Prefix}' namespace and cannot be read or written " +
                "through the connector secret API. That namespace holds Orqentra's own mutation " +
                "coordination state and is not connector secret material.", parameterName);
    }
}

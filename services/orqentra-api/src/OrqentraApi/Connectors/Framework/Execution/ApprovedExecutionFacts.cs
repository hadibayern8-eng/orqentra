using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors.Framework.Execution;

/// <summary>
/// The facts a source-specific runtime-configuration builder is allowed to see, minted ONLY after
/// the generic execution invariant has already been satisfied.
///
/// EVERY FIELD COMES FROM ONE <see cref="ConnectorOwnershipRow"/> INSTANCE. That is the whole point
/// of this type: a builder holds no repository and cannot re-read anything, so it is structurally
/// incapable of deriving a decision across two row versions — the failure mode
/// <c>GetOwnershipRowAsync</c>'s own doc comment exists to prevent. Passing the row itself would
/// hand builders the ownership columns and invite them to re-litigate eligibility; passing a
/// narrowed projection of it does not.
///
/// DELIBERATELY ABSENT:
///   - <c>ConnectorOwnershipState</c> — the generic layer already decided; re-exposing the decision
///     inputs invites a builder to disagree with the decision.
///   - <c>VerifiedConfigurationRevision</c> — consumed by the eligibility rule and by nothing else.
///   - anything Odoo-shaped. <see cref="SourceManagedFallback"/> is the one concession and is
///     deliberately neutral: see its own note.
///
/// Construction is private and the only factory is internal to this namespace, so a builder cannot
/// fabricate "approved" facts for a connector the generic layer would have blocked.
/// </summary>
public sealed record ApprovedExecutionFacts
{
    private ApprovedExecutionFacts() { }

    public required string OrganizationId { get; init; }
    public required Guid ConnectorId { get; init; }

    /// <summary>The persisted adapter identity. Already proven to match the builder's own.</summary>
    public required string SourceSystem { get; init; }

    /// <summary>The stored non-secret document. Empty is a legitimate configured value.</summary>
    public required ConnectorConfigurationDocument Configuration { get; init; }

    /// <summary>The epoch this configuration came from. Carried so a later verification CAS can
    /// certify the EXACT revision that was tested rather than whatever is current when it runs.</summary>
    public required long ConfigurationRevision { get; init; }

    /// <summary>Already proven equal to the registered provider's schema version.</summary>
    public required int? ConfigurationSchemaVersion { get; init; }

    /// <summary>Already parsed and validated. A REFERENCE, never a secret value.</summary>
    public required CredentialReference CredentialReference { get; init; }

    /// <summary>
    /// Runtime detection observed under generic ownership, RAW.
    ///
    /// Deliberately unfiltered: deciding whether a hint still describes the current revision means
    /// knowing that source's key names, and the generic layer must not acquire source-specific
    /// vocabulary. The builder filters it against <see cref="ConfigurationRevision"/>, which travels
    /// with these facts for exactly that purpose — a hint stamped for a superseded revision may have
    /// been observed against a different endpoint entirely and must not be trusted.
    /// </summary>
    public required IReadOnlyDictionary<string, string>? GenericRuntimeHint { get; init; }

    /// <summary>
    /// A source-managed configuration fallback, when the source system registered one and the
    /// generic layer determined it is permitted to run.
    ///
    /// DELIBERATELY NEUTRAL. The generic layer knows only that a fallback EXISTS and that the
    /// generic fences (no pending mutation, latch never set) allow it; it never reads a key, never
    /// names a migration state, and never uses the contents in an eligibility decision. Only the
    /// source that wrote the fallback interprets it. A connector whose source registered no fallback
    /// — every future connector — always sees null here and can ignore this member entirely.
    /// </summary>
    public required SourceManagedFallbackFacts? SourceManagedFallback { get; init; }

    internal static ApprovedExecutionFacts From(
        ConnectorOwnershipRow row,
        CredentialReference credential,
        IReadOnlyDictionary<string, string>? genericRuntimeHint,
        SourceManagedFallbackFacts? fallback) => new()
    {
        OrganizationId = row.OrganizationId,
        ConnectorId = row.ConnectorId,
        SourceSystem = row.SourceSystem,
        Configuration = row.Configuration,
        ConfigurationRevision = row.ConfigurationRevision,
        ConfigurationSchemaVersion = row.ConfigurationSchemaVersion,
        CredentialReference = credential,
        GenericRuntimeHint = genericRuntimeHint,
        SourceManagedFallback = fallback,
    };
}

/// <summary>
/// An opaque, immutable source-managed configuration fallback taken from the SAME ownership row.
///
/// Reuses the row's existing typed shape (<c>IReadOnlyDictionary&lt;string, string&gt;</c>) rather
/// than inventing a parallel DTO — the row already models this correctly and copying it would be a
/// second thing that must agree. The generic layer treats both members as opaque.
/// </summary>
public sealed record SourceManagedFallbackFacts
{
    public required IReadOnlyDictionary<string, string> Snapshot { get; init; }

    /// <summary>Runtime detection observed while the fallback owned execution, or null.</summary>
    public required IReadOnlyDictionary<string, string>? RuntimeHint { get; init; }
}
